using System.Globalization;
using System.Text;
using System.Text.Json;
using CsvHelper;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Managing lists and getting the membership out. The export is the product here — the service
/// collects lists rather than sending to them — so its safety carries most of these tests.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class MailingListAdminServiceTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly List<Guid> _listIds = [];
    private readonly List<Guid> _subscriberIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.ListSubscriptions.Where(s => _listIds.Contains(s.MailingListId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => _listIds.Contains(l.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(n => _pageIds.Contains(n.Id)).ExecuteDeleteAsync();
    }

    private readonly List<Guid> _pageIds = [];

    private async Task<Guid> NewPageAsync(string path, bool deleted = false)
    {
        var id = Guid.NewGuid();
        _pageIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.PageNodes.Add(new PageNode
        {
            Id = id, Segment = path[(path.LastIndexOf('/') + 1)..], Path = path, Title = "Source",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow,
            DeletedDate = deleted ? DateTime.UtcNow : null
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private MailingListAdminService Sut(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) => new(ctx);

    // Two administrators create lists with the same name at the same moment, in two tabs. Both
    // read "name free" before either writes, unless the name check and the insert are serialised.
    // Exactly one list may end up with the name.
    [Fact]
    public async Task TwoCreatesWithTheSameName_AtTheSameMoment_MakeOneList()
    {
        var name = $"Governors {Guid.NewGuid():N}";
        var meet = new MeetAtCommandInterceptor("btrim(", parties: 2, TimeSpan.FromSeconds(3));
        await using var ctxA = fixture.CreateRetryingContext(meet);
        await using var ctxB = fixture.CreateRetryingContext(meet);

        async Task<Guid?> CreateAsync(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx)
        {
            try
            {
                return await Sut(ctx).CreateAsync($"gov-{Guid.NewGuid():N}"[..28], name, null, "admin");
            }
            catch (Exception ex) when (ex is TimeoutException || ex.InnerException is TimeoutException)
            {
                // The serialised create held the other one back past the meeting point.
                return null;
            }
        }

        await Task.WhenAll(CreateAsync(ctxA), CreateAsync(ctxB));

        await using var verify = fixture.CreateContext();
        var ids = await verify.MailingLists.Where(l => l.Name == name).Select(l => l.Id).ToListAsync();
        _listIds.AddRange(ids);
        Assert.Single(ids);
    }

    private async Task<Guid> NewListAsync(NameCollection names = NameCollection.None)
    {
        await using var ctx = fixture.CreateContext();
        var id = await Sut(ctx).CreateAsync($"list-{Guid.NewGuid():N}"[..28], $"KS4 updates {Guid.NewGuid():N}", "About KS4", "admin");
        _listIds.Add(id!.Value);
        if (names != NameCollection.None)
        {
            await ctx.MailingLists.Where(l => l.Id == id.Value)
                .ExecuteUpdateAsync(set => set.SetProperty(l => l.NameCollection, names));
        }
        return id.Value;
    }

    private async Task<Guid> AddMemberAsync(
        Guid listId, string? organisation = "Test School", bool confirmed = true, bool suppressed = false,
        string? laestab = null, string? typeId = null, string? urn = null,
        DateTime? joinedAtUtc = null, DateTime? lastSeenAtUtc = null, string? email = null,
        string? firstName = null, string? lastName = null, Guid? sourcePageNodeId = null,
        string? displayName = null)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, EmailNormalised = email ?? $"{id:N}@school.test", Origin = "Anonymous",
            OrganisationName = organisation,
            OrganisationLaestab = laestab, OrganisationTypeId = typeId, OrganisationUrn = urn,
            ConfirmedAtUtc = confirmed ? DateTime.UtcNow : null,
            SuppressedAtUtc = suppressed ? DateTime.UtcNow : null,
            CreatedAtUtc = DateTime.UtcNow,
            LastSeenAtUtc = lastSeenAtUtc,
            DisplayName = displayName
        });
        ctx.ListSubscriptions.Add(new ListSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = id, MailingListId = listId,
            CreatedAtUtc = joinedAtUtc ?? DateTime.UtcNow, FirstName = firstName, LastName = lastName,
            SourcePageNodeId = sourcePageNodeId
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    // A second subscriber row, not on any list, sharing an address with a list member — the shape
    // a second, un-merged DfE Sign-in account leaves behind (a second anonymous row on the same
    // address is impossible; ux_subscribers_email_anonymous forbids it). Suppressed here so the
    // member sharing its address is suppressed at address level without its own row saying so.
    private async Task<Guid> AddSuppressedRowForAddressAsync(string email)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = $"dsi-{id:N}", EmailNormalised = email, Origin = "SignedIn",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
            SuppressedAtUtc = DateTime.UtcNow, SuppressionReason = "permanent-failure"
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    // ── Management ──────────────────────────────────────────────────────────

    [Fact]
    public async Task CreatingAList_NormalisesTheKey()
    {
        await using var ctx = fixture.CreateContext();
        var id = await Sut(ctx).CreateAsync("KS4 Updates 2026", $"KS4 updates {Guid.NewGuid():N}", null, "admin");
        _listIds.Add(id!.Value);

        var list = await ctx.MailingLists.SingleAsync(l => l.Id == id);
        Assert.Equal("ks4-updates-2026", list.Key);
    }

    [Fact]
    public async Task ADuplicateKeyIsRefused()
    {
        // Two lists on one key would make which one a visitor joined depend on row order.
        await using var ctx = fixture.CreateContext();
        var key = $"dupe-{Guid.NewGuid():N}"[..28];
        var first = await Sut(ctx).CreateAsync(key, "First", null, "admin");
        _listIds.Add(first!.Value);

        Assert.Null(await Sut(ctx).CreateAsync(key, "Second", null, "admin"));
    }

    [Fact]
    public async Task ClosingAListKeepsItsMembers()
    {
        // There is deliberately no delete: deleting would destroy the record of who asked to be on
        // it, which is the one thing a mailing list exists to hold.
        var listId = await NewListAsync();
        await AddMemberAsync(listId);
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).SetActiveAsync(listId, isActive: false, "admin");

        var summary = await Sut(ctx).GetAsync(listId);
        Assert.False(summary!.IsActive);
        Assert.Equal(1, summary.ActiveMembers);
    }

    [Fact]
    public async Task Closing_WithAStaleVersion_IsRefused_AndLeavesTheListOpen()
    {
        var listId = await NewListAsync();
        uint seen;
        await using (var read = fixture.CreateContext()) seen = await Sut(read).GetRowVersionAsync(listId);
        await using (var other = fixture.CreateContext())
            await Sut(other).UpdateAsync(listId, "Renamed meanwhile", null, "other-admin");

        await using var ctx = fixture.CreateContext();
        await Assert.ThrowsAsync<ConcurrencyConflictException>(
            () => Sut(ctx).SetActiveAsync(listId, isActive: false, "admin", seen));

        await using var verify = fixture.CreateContext();
        Assert.True((await Sut(verify).GetAsync(listId))!.IsActive);
    }

    [Fact]
    public async Task Closing_WithTheCurrentVersion_Closes()
    {
        var listId = await NewListAsync();
        uint seen;
        await using (var read = fixture.CreateContext()) seen = await Sut(read).GetRowVersionAsync(listId);

        await using var ctx = fixture.CreateContext();
        await Sut(ctx).SetActiveAsync(listId, isActive: false, "admin", seen);

        await using var verify = fixture.CreateContext();
        Assert.False((await Sut(verify).GetAsync(listId))!.IsActive);
    }

    [Fact]
    public async Task TheSummaryCarriesTheSameVersionAsGetRowVersion()
    {
        var listId = await NewListAsync();
        await using var ctx = fixture.CreateContext();

        var summary = await Sut(ctx).GetAsync(listId);

        Assert.Equal(await Sut(ctx).GetRowVersionAsync(listId), summary!.Version);
    }

    // Closing or reopening a list is an admin action, so the audit names who did it, as the
    // delete and the export do. The actor comes from the caller, not from the context's user.
    [Theory]
    [InlineData(false, "MailingListClose")]
    [InlineData(true, "MailingListReopen")]
    public async Task ClosingOrReopeningAList_RecordsWhoDidItInTheAudit(bool isActive, string action)
    {
        var listId = await NewListAsync();
        await using (var ctx = fixture.CreateContext())
        {
            if (isActive) await Sut(ctx).SetActiveAsync(listId, isActive: false, "someone-else");
            await Sut(ctx).SetActiveAsync(listId, isActive, "admin-sub");
        }

        await using var verify = fixture.CreateContext();
        var entry = await verify.AuditEntries
            .Where(a => a.EntityType == "MailingList" && a.EntityId == listId.ToString() && a.Action == action)
            .SingleAsync();
        Assert.Equal("admin-sub", entry.UserId);
        using var doc = JsonDocument.Parse(entry.NewValues!);
        Assert.Equal(isActive, doc.RootElement.GetProperty("isActive").GetBoolean());
    }

    // A close of a list that is already closed changes nothing, so it writes no audit row.
    [Fact]
    public async Task ClosingAClosedList_WritesNoSecondAuditRow()
    {
        var listId = await NewListAsync();
        await using (var ctx = fixture.CreateContext())
        {
            await Sut(ctx).SetActiveAsync(listId, isActive: false, "admin-sub");
            await Sut(ctx).SetActiveAsync(listId, isActive: false, "admin-sub");
            await Sut(ctx).SetActiveAsync(Guid.NewGuid(), isActive: false, "admin-sub");
        }

        await using var verify = fixture.CreateContext();
        Assert.Equal(1, await verify.AuditEntries.CountAsync(
            a => a.EntityId == listId.ToString() && a.Action == "MailingListClose"));
    }

    [Fact]
    public async Task ActiveMembers_ExcludesAMemberSharingAnAddressWithASuppressedRow()
    {
        // The suppression is address-level: a member whose own row looks clean must not count as
        // active, be offered under Mailable, or export with Suppressed=false, when the address it
        // shares with another, unrelated row has bounced.
        var listId = await NewListAsync();
        var sharedEmail = $"shared-{Guid.NewGuid():N}@school.test";
        await AddMemberAsync(listId, email: sharedEmail);
        await AddSuppressedRowForAddressAsync(sharedEmail);
        await using var ctx = fixture.CreateContext();

        var summary = await Sut(ctx).GetAsync(listId);

        Assert.Equal(0, summary!.ActiveMembers);
    }

    [Fact]
    public async Task Filter_Mailable_ExcludesAMemberSharingAnAddressWithASuppressedRow()
    {
        var listId = await NewListAsync();
        var sharedEmail = $"shared-mailable-{Guid.NewGuid():N}@school.test";
        await AddMemberAsync(listId, email: sharedEmail);
        await AddSuppressedRowForAddressAsync(sharedEmail);
        await using var ctx = fixture.CreateContext();

        var members = await Sut(ctx).GetMembersAsync(
            listId, new MailingListMemberFilter { Status = MailingListMemberStatus.Mailable });

        Assert.Empty(members);
    }

    [Fact]
    public async Task Filter_Suppressed_IncludesAMemberSharingAnAddressWithASuppressedRow()
    {
        var listId = await NewListAsync();
        var sharedEmail = $"shared-suppressed-{Guid.NewGuid():N}@school.test";
        await AddMemberAsync(listId, email: sharedEmail);
        await AddSuppressedRowForAddressAsync(sharedEmail);
        await using var ctx = fixture.CreateContext();

        var members = await Sut(ctx).GetMembersAsync(
            listId, new MailingListMemberFilter { Status = MailingListMemberStatus.Suppressed });

        Assert.Equal(sharedEmail, Assert.Single(members).Email);
    }

    [Fact]
    public async Task TheExport_MarksAMemberSharingAnAddressWithASuppressedRowAsSuppressed()
    {
        var listId = await NewListAsync();
        var sharedEmail = $"shared-export-{Guid.NewGuid():N}@school.test";
        await AddMemberAsync(listId, email: sharedEmail);
        await AddSuppressedRowForAddressAsync(sharedEmail);
        await using var ctx = fixture.CreateContext();

        var csv = Encoding.UTF8.GetString(await Sut(ctx).ExportCsvAsync(
            listId, new MailingListMemberFilter { Status = MailingListMemberStatus.All }));
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var header = lines[0].TrimStart('﻿').Split(',');
        var suppressedColumn = Array.IndexOf(header, "Suppressed");
        var row = lines[1].Split(',');

        Assert.Equal("Yes", row[suppressedColumn]);
    }

    [Fact]
    public async Task CountsSeparateMailableMembersFromUnconfirmedOnes()
    {
        var listId = await NewListAsync();
        await AddMemberAsync(listId);
        await AddMemberAsync(listId, confirmed: false);
        await AddMemberAsync(listId, suppressed: true);
        await using var ctx = fixture.CreateContext();

        var summary = await Sut(ctx).GetAsync(listId);

        Assert.Equal(1, summary!.ActiveMembers);
        Assert.Equal(1, summary.UnconfirmedMembers);
    }

    // ── Export ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheExportNeutralisesAnOrganisationNameThatWouldBecomeAFormula()
    {
        // The reason CsvField exists. Organisation names come from an identity provider and from
        // open signup, so they are not values this service authored — and an export is a file a
        // person downloads and double-clicks.
        var listId = await NewListAsync();
        await AddMemberAsync(listId, organisation: "=HYPERLINK(\"http://evil.test\",\"Click\")");
        await using var ctx = fixture.CreateContext();

        var csv = Encoding.UTF8.GetString(await Sut(ctx).ExportCsvAsync(listId, new MailingListMemberFilter()));

        Assert.DoesNotContain(",=HYPERLINK", csv);
        Assert.Contains("'=HYPERLINK", csv);
    }

    [Fact]
    public async Task TheExportQuotesACommaInAnOrganisationName()
    {
        var listId = await NewListAsync();
        await AddMemberAsync(listId, organisation: "St Mary's, Barnet");
        await using var ctx = fixture.CreateContext();

        var csv = Encoding.UTF8.GetString(await Sut(ctx).ExportCsvAsync(listId, new MailingListMemberFilter()));

        Assert.Contains("\"St Mary's, Barnet\"", csv);
    }

    // A list that collects no names shows none: not the name from DfE Sign-in, and not names typed
    // while the list still asked for them. The rows keep them, so they show again if the list asks
    // for names later.
    [Theory]
    [InlineData(NameCollection.None, null)]
    [InlineData(NameCollection.Optional, "Sam Taylor")]
    [InlineData(NameCollection.Required, "Sam Taylor")]
    public async Task Names_AreShownAndExportedOnlyForAListThatCollectsNames(
        NameCollection collection, string? expected)
    {
        var listId = await NewListAsync();
        await using (var seed = fixture.CreateContext())
        {
            await seed.MailingLists.Where(l => l.Id == listId)
                .ExecuteUpdateAsync(set => set.SetProperty(l => l.NameCollection, collection));
        }
        await AddMemberAsync(listId, displayName: "Sam Taylor", firstName: "Robin", lastName: "Quennell");
        await using var ctx = fixture.CreateContext();

        var page = await Sut(ctx).GetMembersPageAsync(listId, new MailingListMemberFilter(), 1, 20);
        var csv = Encoding.UTF8.GetString(await Sut(ctx).ExportCsvAsync(listId, new MailingListMemberFilter()));

        var member = Assert.Single(page.Members);
        Assert.Equal(expected, member.DisplayName);
        Assert.Equal(expected is null ? null : "Robin", member.FirstName);
        Assert.Equal(expected is null ? null : "Quennell", member.LastName);
        foreach (var name in new[] { "Sam Taylor", "Robin", "Quennell" })
        {
            Assert.Equal(expected is not null, csv.Contains(name, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task TheExportCarriesAHeaderRowAndOneRowPerMember()
    {
        var listId = await NewListAsync();
        await AddMemberAsync(listId);
        await AddMemberAsync(listId);
        await using var ctx = fixture.CreateContext();

        var csv = Encoding.UTF8.GetString(await Sut(ctx).ExportCsvAsync(listId, new MailingListMemberFilter()));
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.StartsWith("Email,First name,Last name,Sign-in name,Organisation", lines[0].TrimStart('﻿'));
        Assert.Equal(3, lines.Length);
    }

    [Fact]
    public async Task TheExportDefaultsToMailableMembersOnly()
    {
        // The usual reason to export is to send to the list, and an unconfirmed or suppressed
        // address must never reach a sending tool.
        var listId = await NewListAsync();
        await AddMemberAsync(listId);
        await AddMemberAsync(listId, confirmed: false);
        await AddMemberAsync(listId, suppressed: true);
        await using var ctx = fixture.CreateContext();

        var csv = Encoding.UTF8.GetString(await Sut(ctx).ExportCsvAsync(listId, new MailingListMemberFilter()));

        Assert.Equal(2, csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public async Task TheExportCanIncludeEverybodyWhenAsked()
    {
        var listId = await NewListAsync();
        await AddMemberAsync(listId);
        await AddMemberAsync(listId, confirmed: false);
        await using var ctx = fixture.CreateContext();

        var csv = Encoding.UTF8.GetString(
            await Sut(ctx).ExportCsvAsync(listId, new MailingListMemberFilter { Status = MailingListMemberStatus.All }));

        Assert.Equal(3, csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public async Task TheExportStartsWithAUtf8Bom()
    {
        // Without it Excel renders a school name with an accent as mojibake.
        var listId = await NewListAsync();
        await using var ctx = fixture.CreateContext();

        var bytes = await Sut(ctx).ExportCsvAsync(listId, new MailingListMemberFilter());

        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes.Take(3).ToArray());
    }

    [Fact]
    public async Task MembersCanBeFilteredByOrganisation()
    {
        var listId = await NewListAsync();
        await AddMemberAsync(listId, organisation: "Barnet High");
        await AddMemberAsync(listId, organisation: "Camden Primary");
        await using var ctx = fixture.CreateContext();

        var members = await Sut(ctx).GetMembersAsync(
            listId, new MailingListMemberFilter { Search = "barnet" });

        Assert.Equal("Barnet High", Assert.Single(members).OrganisationName);
    }

    // ── Totals and recent joiners ───────────────────────────────────────────

    [Fact]
    public async Task IndexTotal_EqualsTheListSubscriptionRowCount()
    {
        var listId = await NewListAsync();
        await AddMemberAsync(listId);
        await AddMemberAsync(listId, confirmed: false);
        await AddMemberAsync(listId, suppressed: true);
        await using var ctx = fixture.CreateContext();

        var summary = await Sut(ctx).GetAsync(listId);

        Assert.Equal(3, summary!.TotalMembers);
        Assert.Equal(3, await ctx.ListSubscriptions.CountAsync(s => s.MailingListId == listId));
    }

    [Fact]
    public async Task IndexCountsRecentJoiners()
    {
        var listId = await NewListAsync();
        await AddMemberAsync(listId, joinedAtUtc: DateTime.UtcNow.AddDays(-2));
        await AddMemberAsync(listId, joinedAtUtc: DateTime.UtcNow.AddDays(-20));
        await AddMemberAsync(listId, joinedAtUtc: DateTime.UtcNow.AddDays(-60));
        await using var ctx = fixture.CreateContext();

        var summary = await Sut(ctx).GetAsync(listId);

        Assert.Equal(1, summary!.JoinedLast7Days);
        Assert.Equal(2, summary.JoinedLast30Days);
    }

    // ── Lookup ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetByKey_FindsTheList_CaseInsensitively_AndIsNullForAnUnknownKey()
    {
        var listId = await NewListAsync();
        await using var ctx = fixture.CreateContext();
        var key = (await Sut(ctx).GetAsync(listId))!.Key;

        var found = await Sut(ctx).GetByKeyAsync(key.ToUpperInvariant());

        Assert.Equal(listId, found!.Id);
        Assert.Null(await Sut(ctx).GetByKeyAsync("no-such-list"));
    }

    [Fact]
    public async Task CreatingAList_WithTheReservedKeyNew_IsRefused()
    {
        await using var ctx = fixture.CreateContext();

        Assert.Null(await Sut(ctx).CreateAsync("new", "New list", null, "admin"));
    }

    // ── Filtering ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData(MailingListMemberStatus.Mailable, 1)]
    [InlineData(MailingListMemberStatus.All, 3)]
    [InlineData(MailingListMemberStatus.Unconfirmed, 1)]
    [InlineData(MailingListMemberStatus.Suppressed, 1)]
    public async Task Filter_Status_Mailable_All_Unconfirmed_Suppressed(
        MailingListMemberStatus status, int expectedCount)
    {
        var listId = await NewListAsync();
        await AddMemberAsync(listId);
        await AddMemberAsync(listId, confirmed: false);
        await AddMemberAsync(listId, suppressed: true);
        await using var ctx = fixture.CreateContext();

        var members = await Sut(ctx).GetMembersAsync(listId, new MailingListMemberFilter { Status = status });

        Assert.Equal(expectedCount, members.Count);
    }

    [Fact]
    public async Task Filter_JoinedBetween_IncludesBothBoundaryDays()
    {
        var listId = await NewListAsync();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await AddMemberAsync(listId, joinedAtUtc: DateTime.UtcNow.AddDays(-10));
        await AddMemberAsync(listId, joinedAtUtc: DateTime.UtcNow.AddDays(-5));
        await AddMemberAsync(listId, joinedAtUtc: DateTime.UtcNow.AddDays(-1));
        await using var ctx = fixture.CreateContext();

        var members = await Sut(ctx).GetMembersAsync(listId, new MailingListMemberFilter
        {
            Status = MailingListMemberStatus.All,
            JoinedFrom = today.AddDays(-5),
            JoinedTo = today.AddDays(-1)
        });

        Assert.Equal(2, members.Count);
    }

    [Fact]
    public async Task Filter_JoinedTo_AtDateOnlyMaxValue_DoesNotThrow()
    {
        var listId = await NewListAsync();
        await AddMemberAsync(listId, joinedAtUtc: DateTime.UtcNow.AddDays(-1));
        await using var ctx = fixture.CreateContext();

        var members = await Sut(ctx).GetMembersAsync(listId, new MailingListMemberFilter
        {
            Status = MailingListMemberStatus.All, JoinedTo = DateOnly.MaxValue
        });

        Assert.Single(members);
    }

    [Fact]
    public async Task Filter_LocalAuthority_MatchesTheLaestabPrefix()
    {
        var listId = await NewListAsync();
        await AddMemberAsync(listId, laestab: "9334070");
        await AddMemberAsync(listId, laestab: "9331234");
        await AddMemberAsync(listId, laestab: "2011234");
        await AddMemberAsync(listId, laestab: null);
        await using var ctx = fixture.CreateContext();

        var members = await Sut(ctx).GetMembersAsync(listId, new MailingListMemberFilter
        {
            Status = MailingListMemberStatus.All, LocalAuthority = "933"
        });

        Assert.Equal(2, members.Count);
    }

    [Fact]
    public async Task Filter_OrganisationType_MatchesExactly()
    {
        var listId = await NewListAsync();
        await AddMemberAsync(listId, typeId: "11");
        await AddMemberAsync(listId, typeId: "28");
        await using var ctx = fixture.CreateContext();

        var members = await Sut(ctx).GetMembersAsync(listId, new MailingListMemberFilter
        {
            Status = MailingListMemberStatus.All, OrganisationTypeId = "11"
        });

        Assert.Equal("11", Assert.Single(members).OrganisationTypeId);
    }

    [Fact]
    public async Task Filter_SeenWithinDays_ExcludesStaleAndNeverSeen()
    {
        var listId = await NewListAsync();
        await AddMemberAsync(listId, lastSeenAtUtc: DateTime.UtcNow.AddDays(-3));
        await AddMemberAsync(listId, lastSeenAtUtc: DateTime.UtcNow.AddDays(-60));
        await AddMemberAsync(listId, lastSeenAtUtc: null);
        await using var ctx = fixture.CreateContext();

        var members = await Sut(ctx).GetMembersAsync(listId, new MailingListMemberFilter
        {
            Status = MailingListMemberStatus.All, SeenWithinDays = 30
        });

        Assert.Single(members);
    }

    [Fact]
    public async Task Filters_ComposeAsAnd()
    {
        var listId = await NewListAsync();
        await AddMemberAsync(listId, laestab: "9334070", typeId: "11");
        await AddMemberAsync(listId, laestab: "9334070", typeId: "28");
        await AddMemberAsync(listId, laestab: "2011234", typeId: "11");
        await using var ctx = fixture.CreateContext();

        var members = await Sut(ctx).GetMembersAsync(listId, new MailingListMemberFilter
        {
            Status = MailingListMemberStatus.All, LocalAuthority = "933", OrganisationTypeId = "11"
        });

        Assert.Single(members);
    }

    [Fact]
    public async Task Members_AreOrderedNewestJoinerFirst_WithAStableTieBreak()
    {
        var listId = await NewListAsync();
        var same = DateTime.UtcNow.AddDays(-1);
        var idA = await AddMemberAsync(listId, joinedAtUtc: same);
        var idB = await AddMemberAsync(listId, joinedAtUtc: same);
        var newest = await AddMemberAsync(listId, joinedAtUtc: DateTime.UtcNow);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        var first = await sut.GetMembersAsync(listId, new MailingListMemberFilter { Status = MailingListMemberStatus.All });
        var second = await sut.GetMembersAsync(listId, new MailingListMemberFilter { Status = MailingListMemberStatus.All });

        // The most recent joiner sorts first; the tie-break itself is on the subscription row's own
        // id (not exposed here), so what matters is that repeated calls agree with each other.
        Assert.Equal($"{newest:N}@school.test", first[0].Email);
        var tieEmails = new[] { $"{idA:N}@school.test", $"{idB:N}@school.test" };
        Assert.Equal(tieEmails.OrderBy(e => e), first.Skip(1).Select(m => m.Email).OrderBy(e => e));
        Assert.Equal(first.Select(m => m.Email), second.Select(m => m.Email));
    }

    [Fact]
    public async Task Page_ReturnsTheRequestedSliceAndTheTotal()
    {
        var listId = await NewListAsync();
        for (var i = 0; i < 5; i++)
        {
            await AddMemberAsync(listId, joinedAtUtc: DateTime.UtcNow.AddMinutes(-i));
        }
        await using var ctx = fixture.CreateContext();

        var page = await Sut(ctx).GetMembersPageAsync(
            listId, new MailingListMemberFilter { Status = MailingListMemberStatus.All }, page: 3, pageSize: 2);

        Assert.Single(page.Members);
        Assert.Equal(5, page.Total);
    }

    [Fact]
    public async Task Page_OverflowingPageNumber_ReturnsAnEmptyPage_NotAWrappedSkip()
    {
        var listId = await NewListAsync();
        await AddMemberAsync(listId);
        await using var ctx = fixture.CreateContext();

        // (page - 1) * pageSize must not be computed in a way that overflows int and wraps back
        // round to a small or negative skip — that would silently return page-1 rows again.
        var page = await Sut(ctx).GetMembersPageAsync(
            listId, new MailingListMemberFilter { Status = MailingListMemberStatus.All },
            page: 107374184, pageSize: 20);

        Assert.Empty(page.Members);
        Assert.Equal(1, page.Total);
    }

    [Fact]
    public async Task FilteredExport_ProducesExactlyTheScreenRows_InTheSameOrder()
    {
        var listId = await NewListAsync();
        for (var i = 0; i < 7; i++)
        {
            var la = i % 2 == 0 ? "9330000" : "2010000";
            await AddMemberAsync(listId, laestab: la, joinedAtUtc: DateTime.UtcNow.AddMinutes(-i));
        }
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var filter = new MailingListMemberFilter { Status = MailingListMemberStatus.All, LocalAuthority = "933" };

        var screenEmails = new List<string>();
        for (var page = 1; ; page++)
        {
            var result = await sut.GetMembersPageAsync(listId, filter, page, pageSize: 2);
            if (result.Members.Count == 0) break;
            screenEmails.AddRange(result.Members.Select(m => m.Email));
            if (screenEmails.Count >= result.Total) break;
        }

        var csv = Encoding.UTF8.GetString(await sut.ExportCsvAsync(listId, filter));
        using var reader = new StringReader(csv);
        using var csvReader = new CsvReader(reader, CultureInfo.InvariantCulture);
        await csvReader.ReadAsync();
        csvReader.ReadHeader();
        var exportEmails = new List<string>();
        while (await csvReader.ReadAsync())
        {
            exportEmails.Add(csvReader.GetField(0)!);
        }

        Assert.Equal(4, screenEmails.Count);
        Assert.Equal(screenEmails, exportEmails);
    }

    [Fact]
    public async Task FilterOptions_ListDistinctTypesAndLocalAuthorities_OnThisListOnly()
    {
        var listId = await NewListAsync();
        var otherListId = await NewListAsync();
        await AddMemberAsync(listId, laestab: "9334070", typeId: "11");
        await AddMemberAsync(listId, laestab: "9331234", typeId: "11");
        await AddMemberAsync(otherListId, laestab: "9999999", typeId: "99");
        await using var ctx = fixture.CreateContext();

        var options = await Sut(ctx).GetFilterOptionsAsync(listId);

        Assert.Equal(["11"], options.OrganisationTypeIds);
        Assert.Equal(["933"], options.LocalAuthorities);
    }

    // ── Export audit ────────────────────────────────────────────────────────

    [Fact]
    public async Task RecordExport_WritesAnAuditEntryWithTheKeyFiltersAndRowCount()
    {
        var listId = await NewListAsync();
        await AddMemberAsync(listId, laestab: "9334070");
        await AddMemberAsync(listId, laestab: "9331234");
        await using var ctx = fixture.CreateContext();
        var filter = new MailingListMemberFilter { Status = MailingListMemberStatus.All, LocalAuthority = "933" };

        var count = await Sut(ctx).RecordExportAsync(listId, filter, "admin-sub");

        Assert.Equal(2, count);
        var entry = await ctx.AuditEntries
            .Where(a => a.EntityType == "MailingList" && a.Action == "MailingListExport")
            .OrderByDescending(a => a.Id)
            .FirstAsync();
        Assert.Equal(listId.ToString(), entry.EntityId);
        Assert.Equal("admin-sub", entry.UserId);

        using var doc = JsonDocument.Parse(entry.NewValues!);
        Assert.Equal(2, doc.RootElement.GetProperty("rowCount").GetInt32());
        Assert.Equal("933", doc.RootElement.GetProperty("filters").GetProperty("localAuthority").GetString());
        Assert.Equal("All", doc.RootElement.GetProperty("filters").GetProperty("status").GetString());
    }

    [Fact]
    public async Task RecordExport_PutsNoMemberAddressInTheAuditPayload()
    {
        var listId = await NewListAsync();
        var subscriberId = await AddMemberAsync(listId);
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).RecordExportAsync(listId, new MailingListMemberFilter(), "admin-sub");

        var entry = await ctx.AuditEntries
            .Where(a => a.EntityType == "MailingList" && a.Action == "MailingListExport")
            .OrderByDescending(a => a.Id)
            .FirstAsync();
        Assert.DoesNotContain($"{subscriberId:N}@school.test", entry.NewValues);
    }

    [Fact]
    public async Task RecordExport_StoresWhetherASearchWasApplied_NotTheSearchText()
    {
        var listId = await NewListAsync();
        await AddMemberAsync(listId, email: "someone@example.test");
        await using var ctx = fixture.CreateContext();
        var filter = new MailingListMemberFilter { Search = "someone@example.test" };

        await Sut(ctx).RecordExportAsync(listId, filter, "admin-sub");

        var entry = await ctx.AuditEntries
            .Where(a => a.EntityType == "MailingList" && a.Action == "MailingListExport")
            .OrderByDescending(a => a.Id)
            .FirstAsync();

        Assert.NotNull(entry.NewValues);
        Assert.DoesNotContain('@', entry.NewValues);
        Assert.DoesNotContain("someone", entry.NewValues);
        using var doc = JsonDocument.Parse(entry.NewValues);
        Assert.True(doc.RootElement.GetProperty("filters").GetProperty("searchApplied").GetBoolean());
    }

    [Fact]
    public async Task Create_StoresTheNameCollectionSetting()
    {
        var key = $"list-{Guid.NewGuid():N}"[..28];
        await using var ctx = fixture.CreateContext();
        var id = await Sut(ctx).CreateAsync(key, $"KS4 updates {Guid.NewGuid():N}", null, "admin", NameCollection.Required);
        _listIds.Add(id!.Value);

        var summary = await Sut(ctx).GetAsync(id.Value);
        Assert.Equal(NameCollection.Required, summary!.NameCollection);
    }

    [Fact]
    public async Task Update_ChangesTheNameCollectionSetting_AndLeavesExistingNamesAlone()
    {
        var listId = await NewListAsync();
        var subscriberId = await AddMemberAsync(listId);
        await using (var ctx = fixture.CreateContext())
        {
            var membership = await ctx.ListSubscriptions.SingleAsync(s => s.SubscriberId == subscriberId);
            membership.FirstName = "Zebedee";
            await ctx.SaveChangesAsync();
        }

        await using var ctx2 = fixture.CreateContext();
        await Sut(ctx2).UpdateAsync(listId, $"KS4 updates {Guid.NewGuid():N}", null, "admin", NameCollection.Optional);

        var summary = await Sut(ctx2).GetAsync(listId);
        Assert.Equal(NameCollection.Optional, summary!.NameCollection);

        var stillNamed = await ctx2.ListSubscriptions.SingleAsync(s => s.SubscriberId == subscriberId);
        Assert.Equal("Zebedee", stillNamed.FirstName);
    }

    [Fact]
    public async Task Members_CarryTheNamesGivenForThisList()
    {
        var listId = await NewListAsync(NameCollection.Optional);
        await AddMemberAsync(listId, firstName: "Zebedee", lastName: "Quennell");
        await using var ctx = fixture.CreateContext();

        var members = await Sut(ctx).GetMembersAsync(listId, new MailingListMemberFilter { Status = MailingListMemberStatus.All });

        var member = Assert.Single(members);
        Assert.Equal("Zebedee", member.FirstName);
        Assert.Equal("Quennell", member.LastName);
    }

    [Fact]
    public async Task Search_MatchesAFirstOrLastName()
    {
        var listId = await NewListAsync(NameCollection.Optional);
        await AddMemberAsync(listId, firstName: "Ottoline", lastName: "Vasquez-Hart");
        await AddMemberAsync(listId, firstName: "Someone", lastName: "Else");
        await using var ctx = fixture.CreateContext();

        var members = await Sut(ctx).GetMembersAsync(
            listId, new MailingListMemberFilter { Status = MailingListMemberStatus.All, Search = "vasquez" });

        var member = Assert.Single(members);
        Assert.Equal("Ottoline", member.FirstName);
    }

    // The names of a list that collects none are not shown, so a search must not find a row by them.
    [Fact]
    public async Task Search_OnAListThatCollectsNoNames_DoesNotMatchAStoredName()
    {
        var listId = await NewListAsync();
        await AddMemberAsync(listId, firstName: "Ottoline", lastName: "Vasquez-Hart");
        await using var ctx = fixture.CreateContext();

        var members = await Sut(ctx).GetMembersAsync(
            listId, new MailingListMemberFilter { Status = MailingListMemberStatus.All, Search = "vasquez" });

        Assert.Empty(members);
    }

    [Fact]
    public async Task ClosingAList_IsAuditedWithWhoDidIt()
    {
        var listId = await NewListAsync();
        await using var ctx = fixture.CreateContext();

        await Sut(ctx).SetActiveAsync(listId, isActive: false, "admin-sub");

        var entry = await ctx.AuditEntries
            .Where(a => a.EntityType == "MailingList" && a.EntityId == listId.ToString() && a.Action == "Update")
            .OrderByDescending(a => a.Id)
            .FirstAsync();
        Assert.Contains("IsActive", entry.ChangedColumns);
    }

    [Fact]
    public async Task Members_CarryTheSubscriberIdSoTheScreenCanLinkToThePerson()
    {
        var listId = await NewListAsync();
        var subscriberId = await AddMemberAsync(listId);
        await using var ctx = fixture.CreateContext();

        var members = await Sut(ctx).GetMembersAsync(listId, new MailingListMemberFilter());

        Assert.Equal(subscriberId, Assert.Single(members).SubscriberId);
    }

    [Fact]
    public async Task Members_CarryTheSourcePagePath()
    {
        var path = $"src-{Guid.NewGuid():N}/sign-up";
        var pageId = await NewPageAsync(path);
        var listId = await NewListAsync();
        await AddMemberAsync(listId, sourcePageNodeId: pageId);
        await using var ctx = fixture.CreateContext();

        var members = await Sut(ctx).GetMembersAsync(listId, new MailingListMemberFilter());

        Assert.Equal("/" + path, Assert.Single(members).SourcePagePath);
    }

    [Fact]
    public async Task Members_SourcePageOfADeletedPage_StillShowsItsPath()
    {
        var path = $"gone-{Guid.NewGuid():N}";
        var pageId = await NewPageAsync(path, deleted: true);
        var listId = await NewListAsync();
        await AddMemberAsync(listId, sourcePageNodeId: pageId);
        await using var ctx = fixture.CreateContext();

        var members = await Sut(ctx).GetMembersAsync(listId, new MailingListMemberFilter());

        Assert.Equal("/" + path, Assert.Single(members).SourcePagePath);
    }

    [Fact]
    public async Task Members_SourcePageMissing_IsNull()
    {
        var listId = await NewListAsync();
        await AddMemberAsync(listId);
        await AddMemberAsync(listId, sourcePageNodeId: Guid.NewGuid());
        await using var ctx = fixture.CreateContext();

        var members = await Sut(ctx).GetMembersAsync(listId, new MailingListMemberFilter());

        Assert.Equal(2, members.Count);
        Assert.All(members, m => Assert.Null(m.SourcePagePath));
    }
}
