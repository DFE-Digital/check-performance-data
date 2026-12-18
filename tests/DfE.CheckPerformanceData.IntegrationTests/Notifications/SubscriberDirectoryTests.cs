using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Finding a subscriber by address or name, and reading everything held about one address. Each
/// test seeds and cleans its own rows by a unique, per-test marker in the address, because search
/// runs over the whole table and a stray row from another test would silently change a count.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class SubscriberDirectoryTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _listIds = [];
    private readonly List<Guid> _logIds = [];
    private readonly List<Guid> _pageIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.EmailLogEntries.Where(e => _logIds.Contains(e.Id)).ExecuteDeleteAsync();
        await ctx.ListSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => _subscriberIds.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => _listIds.Contains(l.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => _pageIds.Contains(p.Id)).ExecuteDeleteAsync();
    }

    private SubscriberDirectory Sut(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) => new(ctx);

    private async Task<Guid> SeedListAsync()
    {
        var id = Guid.NewGuid();
        _listIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = id, Key = $"dir-{id:N}"[..30], Name = "Directory test list", CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SeedSubscriberAsync(
        string email, string? displayName = null, bool signedIn = false, bool confirmed = true,
        bool suppressed = false, string? suppressionReason = "permanent-failure",
        string? organisationName = null, string? urn = null, string? ukprn = null, string? laestab = null)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = signedIn ? $"dsi-{id:N}" : null, EmailNormalised = email,
            DisplayName = displayName, Origin = signedIn ? "SignedIn" : "Anonymous",
            ConfirmedAtUtc = confirmed ? DateTime.UtcNow : null,
            SuppressedAtUtc = suppressed ? DateTime.UtcNow : null,
            SuppressionReason = suppressed ? suppressionReason : null,
            OrganisationName = organisationName, OrganisationUrn = urn, Ukprn = ukprn,
            OrganisationLaestab = laestab,
            CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task FollowPageAsync(Guid subscriberId, string? firstName = null, string? lastName = null)
    {
        var pageId = Guid.NewGuid();
        _pageIds.Add(pageId);
        var slug = pageId.ToString("N")[..12];
        await using var ctx = fixture.CreateContext();
        ctx.PageNodes.Add(new PageNode
        {
            Id = pageId, Segment = slug, Path = $"dir-{slug}", Title = "Directory followed page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        ctx.PageSubscriptions.Add(new PageSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = subscriberId, PageNodeId = pageId,
            CreatedAtUtc = DateTime.UtcNow, FirstName = firstName, LastName = lastName
        });
        await ctx.SaveChangesAsync();
    }

    private async Task JoinListAsync(Guid subscriberId, Guid listId, string? firstName = null, string? lastName = null)
    {
        await using var ctx = fixture.CreateContext();
        ctx.ListSubscriptions.Add(new ListSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = subscriberId, MailingListId = listId,
            CreatedAtUtc = DateTime.UtcNow, FirstName = firstName, LastName = lastName
        });
        await ctx.SaveChangesAsync();
    }

    [Fact]
    public async Task ExactAddress_FindsTheOnePerson()
    {
        var email = $"exact-{Guid.NewGuid():N}@example.test";
        await SeedSubscriberAsync(email);
        await using var ctx = fixture.CreateContext();

        var page = await Sut(ctx).SearchAsync(email, 1, 20);

        var row = Assert.Single(page.Rows);
        Assert.Equal(email, row.Email);
    }

    [Fact]
    public async Task PartialAddress_IsCaseInsensitive()
    {
        var marker = Guid.NewGuid().ToString("N");
        var email = $"partial-{marker}@example.test";
        await SeedSubscriberAsync(email);
        await using var ctx = fixture.CreateContext();

        var page = await Sut(ctx).SearchAsync(marker.ToUpperInvariant(), 1, 20);

        var row = Assert.Single(page.Rows);
        Assert.Equal(email, row.Email);
    }

    [Fact]
    public async Task FirstName_LastName_AndFullName_AllMatch()
    {
        var listId = await SeedListAsync();
        var email = $"names-{Guid.NewGuid():N}@example.test";
        var subscriberId = await SeedSubscriberAsync(email);
        await JoinListAsync(subscriberId, listId, "Zebedee", "Quennell");
        await using var ctx = fixture.CreateContext();

        Assert.Single((await Sut(ctx).SearchAsync("Zebedee", 1, 20)).Rows);
        Assert.Single((await Sut(ctx).SearchAsync("Quennell", 1, 20)).Rows);
        Assert.Single((await Sut(ctx).SearchAsync("Zebedee Quennell", 1, 20)).Rows);
    }

    [Fact]
    public async Task NameGivenOnAPageFollow_IsSearchableByFirstLastAndFullName_WithoutAnyList()
    {
        var email = $"pagenames-{Guid.NewGuid():N}@example.test";
        var subscriberId = await SeedSubscriberAsync(email);
        await FollowPageAsync(subscriberId, "Philomena", "Strangeways");
        await using var ctx = fixture.CreateContext();

        Assert.Single((await Sut(ctx).SearchAsync("Philomena", 1, 20)).Rows);
        Assert.Single((await Sut(ctx).SearchAsync("Strangeways", 1, 20)).Rows);
        var row = Assert.Single((await Sut(ctx).SearchAsync("Philomena Strangeways", 1, 20)).Rows);
        Assert.Contains("Philomena Strangeways", row.Names);
        Assert.Equal(1, row.PageCount);
    }

    [Fact]
    public async Task PageFollowOnlySubscriber_AppearsInTheNoTermListing()
    {
        var email = $"pageonly-{Guid.NewGuid():N}@example.test";
        var subscriberId = await SeedSubscriberAsync(email);
        await FollowPageAsync(subscriberId, "Orlando", "Fenwick");
        await using var ctx = fixture.CreateContext();

        var everyone = await Sut(ctx).SearchAsync(null, 1, 100000);

        var row = Assert.Single(everyone.Rows, r => r.Email == email);
        Assert.Contains("Orlando Fenwick", row.Names);
    }

    [Fact]
    public async Task GetPerson_ShowsTheNameGivenOnAPageFollow()
    {
        var email = $"personpage-{Guid.NewGuid():N}@example.test";
        var subscriberId = await SeedSubscriberAsync(email);
        await FollowPageAsync(subscriberId, "Hepzibah", "Corbett");
        await using var ctx = fixture.CreateContext();

        var person = await Sut(ctx).GetPersonAsync(subscriberId);

        var follow = Assert.Single(person!.Pages.Items);
        Assert.Equal("Hepzibah", follow.FirstName);
        Assert.Equal("Corbett", follow.LastName);
    }

    [Fact]
    public async Task PartOfAnOrganisationName_FindsEveryoneFromThatOrganisation_AndShowsTheOrganisation()
    {
        var marker = Guid.NewGuid().ToString("N")[..12];
        var organisation = $"Oakfield {marker} Academy";
        var first = $"org-a-{Guid.NewGuid():N}@example.test";
        var second = $"org-b-{Guid.NewGuid():N}@example.test";
        await SeedSubscriberAsync(first, signedIn: true, organisationName: organisation);
        await SeedSubscriberAsync(second, signedIn: true, organisationName: organisation);
        await SeedSubscriberAsync($"org-c-{Guid.NewGuid():N}@example.test", signedIn: true,
            organisationName: $"Elsewhere {Guid.NewGuid():N} School");
        await using var ctx = fixture.CreateContext();

        var page = await Sut(ctx).SearchAsync($"oakfield {marker.ToUpperInvariant()}", 1, 20);

        Assert.Equal(2, page.Total);
        Assert.Equal(new[] { first, second }.Order(StringComparer.Ordinal), page.Rows.Select(r => r.Email));
        Assert.All(page.Rows, r => Assert.Equal([organisation], r.Organisations));
    }

    [Theory]
    [InlineData("urn")]
    [InlineData("ukprn")]
    [InlineData("laestab")]
    public async Task AnOrganisationNumber_FindsThePerson(string which)
    {
        var number = Random.Shared.NextInt64(1_000_000_000, 9_999_999_999).ToString();
        var email = $"orgnum-{Guid.NewGuid():N}@example.test";
        await SeedSubscriberAsync(email, signedIn: true, organisationName: "Numbered School",
            urn: which == "urn" ? number : null,
            ukprn: which == "ukprn" ? number : null,
            laestab: which == "laestab" ? number : null);
        await using var ctx = fixture.CreateContext();

        var page = await Sut(ctx).SearchAsync(number, 1, 20);

        var row = Assert.Single(page.Rows);
        Assert.Equal(email, row.Email);
    }

    [Fact]
    public async Task APersonWithNoOrganisation_HasNoOrganisationsOnTheirRow()
    {
        var email = $"noorg-{Guid.NewGuid():N}@example.test";
        await SeedSubscriberAsync(email);
        await using var ctx = fixture.CreateContext();

        var row = Assert.Single((await Sut(ctx).SearchAsync(email, 1, 20)).Rows);
        Assert.Empty(row.Organisations);
    }

    [Fact]
    public async Task TwoRowsOnOneAddress_AreOnePerson()
    {
        var listId = await SeedListAsync();
        var email = $"shared-{Guid.NewGuid():N}@school.test";
        var signedIn = await SeedSubscriberAsync(email, signedIn: true);
        var anonymous = await SeedSubscriberAsync(email);
        await JoinListAsync(signedIn, listId);
        await using var ctx = fixture.CreateContext();

        var page = await Sut(ctx).SearchAsync(email, 1, 20);

        var row = Assert.Single(page.Rows);
        Assert.Equal(1, row.ListCount);
    }

    [Fact]
    public async Task LikeWildcardsInTheTerm_AreLiteral()
    {
        var email = $"wild-{Guid.NewGuid():N}@example.test";
        await SeedSubscriberAsync(email);
        await using var ctx = fixture.CreateContext();

        var page = await Sut(ctx).SearchAsync("%%", 1, 20);

        Assert.DoesNotContain(page.Rows, r => r.Email == email);
    }

    [Fact]
    public async Task Status_SuppressedAddress_ReportsReason()
    {
        var email = $"suppressed-{Guid.NewGuid():N}@example.test";
        await SeedSubscriberAsync(email, suppressed: true, suppressionReason: "manual");
        await using var ctx = fixture.CreateContext();

        var page = await Sut(ctx).SearchAsync(email, 1, 20);

        var row = Assert.Single(page.Rows);
        Assert.Equal(SubscriberStatus.Suppressed, row.Status);
        Assert.Equal("manual", row.SuppressionReason);
    }

    [Fact]
    public async Task Status_NoConfirmedRow_IsUnconfirmed()
    {
        var email = $"unconfirmed-{Guid.NewGuid():N}@example.test";
        await SeedSubscriberAsync(email, confirmed: false);
        await using var ctx = fixture.CreateContext();

        var page = await Sut(ctx).SearchAsync(email, 1, 20);

        Assert.Equal(SubscriberStatus.Unconfirmed, Assert.Single(page.Rows).Status);
    }

    [Fact]
    public async Task Person_ShowsEveryRowForTheAddress()
    {
        var email = $"person-{Guid.NewGuid():N}@school.test";
        var first = await SeedSubscriberAsync(email, signedIn: true);
        await SeedSubscriberAsync(email);
        await using var ctx = fixture.CreateContext();

        var person = await Sut(ctx).GetPersonAsync(first);

        Assert.NotNull(person);
        Assert.Equal(2, person!.Accounts.Count);
    }

    [Fact]
    public async Task Person_ListsMembershipsWithNamesGiven()
    {
        var listId = await SeedListAsync();
        var email = $"person-lists-{Guid.NewGuid():N}@example.test";
        var subscriberId = await SeedSubscriberAsync(email);
        await JoinListAsync(subscriberId, listId, "Ottoline", "Vasquez-Hart");
        await using var ctx = fixture.CreateContext();

        var person = await Sut(ctx).GetPersonAsync(subscriberId);

        var list = Assert.Single(person!.Lists.Items);
        Assert.Equal("Ottoline", list.FirstName);
        Assert.Equal("Vasquez-Hart", list.LastName);
    }

    [Fact]
    public async Task Person_ListsCarryTheListIdAndKey_ForTheLinkAndTheRemoveButton()
    {
        var listId = await SeedListAsync();
        var email = $"person-keys-{Guid.NewGuid():N}@example.test";
        var subscriberId = await SeedSubscriberAsync(email);
        await JoinListAsync(subscriberId, listId);
        await using var ctx = fixture.CreateContext();

        var person = await Sut(ctx).GetPersonAsync(subscriberId);

        var list = Assert.Single(person!.Lists.Items);
        Assert.Equal(listId, list.MailingListId);
        Assert.StartsWith("dir-", list.ListKey);
    }

    [Fact]
    public async Task Person_RecentEmails_ComeFromTheEmailLog_NewestFirst_AndStopAtTwenty()
    {
        var email = $"person-log-{Guid.NewGuid():N}@example.test";
        var subscriberId = await SeedSubscriberAsync(email);
        var other = $"someone-else-{Guid.NewGuid():N}@example.test";
        await using (var seed = fixture.CreateContext())
        {
            for (var i = 0; i < 22; i++)
            {
                seed.EmailLogEntries.Add(LogRow(email, $"Subject {i}", DateTime.UtcNow.AddMinutes(-100 + i), i == 21 ? "Failed" : "Sent"));
            }
            seed.EmailLogEntries.Add(LogRow(other, "Not for this person", DateTime.UtcNow, "Sent"));
            await seed.SaveChangesAsync();
        }
        await using var ctx = fixture.CreateContext();

        var person = await Sut(ctx).GetPersonAsync(subscriberId);

        Assert.Equal(20, person!.RecentEmails.Count);
        Assert.Equal("Subject 21", person.RecentEmails[0].Subject);
        Assert.Equal(EmailLogOutcome.Failed, person.RecentEmails[0].Outcome);
        Assert.DoesNotContain(person.RecentEmails, r => r.Subject == "Not for this person");
        Assert.All(person.RecentEmails, r => Assert.NotEqual(Guid.Empty, r.Id));
    }

    [Fact]
    public async Task Person_RecentEmails_IncludeConfirmationEmailsThatHaveNoSendRecord()
    {
        var email = $"person-confirm-{Guid.NewGuid():N}@example.test";
        var subscriberId = await SeedSubscriberAsync(email);
        await using (var seed = fixture.CreateContext())
        {
            var row = LogRow(email, "Confirm your subscription", DateTime.UtcNow, "Sent");
            row.TemplateKey = "ListSignupConfirmation";
            seed.EmailLogEntries.Add(row);
            await seed.SaveChangesAsync();
        }
        await using var ctx = fixture.CreateContext();

        var person = await Sut(ctx).GetPersonAsync(subscriberId);

        var mail = Assert.Single(person!.RecentEmails);
        Assert.Equal("ListSignupConfirmation", mail.TemplateKey);
    }

    [Fact]
    public async Task Person_RecentEmails_CarryTheClientReference()
    {
        var email = $"person-ref-{Guid.NewGuid():N}@example.test";
        var subscriberId = await SeedSubscriberAsync(email);
        await using (var seed = fixture.CreateContext())
        {
            var row = LogRow(email, "Test", DateTime.UtcNow, "Sent");
            row.ClientReference = "admin-test-email";
            seed.EmailLogEntries.Add(row);
            await seed.SaveChangesAsync();
        }
        await using var ctx = fixture.CreateContext();

        var person = await Sut(ctx).GetPersonAsync(subscriberId);

        Assert.Equal("admin-test-email", Assert.Single(person!.RecentEmails).ClientReference);
    }

    [Fact]
    public async Task FindIdsByAddresses_ReturnsAnIdPerKnownAddress_AndLeavesOutTheRest()
    {
        var known = $"find-known-{Guid.NewGuid():N}@example.test";
        var unknown = $"find-unknown-{Guid.NewGuid():N}@example.test";
        var subscriberId = await SeedSubscriberAsync(known);
        await using var ctx = fixture.CreateContext();

        var found = await Sut(ctx).FindIdsByAddressesAsync([known, unknown, known]);

        Assert.Equal(subscriberId, found[known]);
        Assert.False(found.ContainsKey(unknown));
        Assert.Empty(await Sut(ctx).FindIdsByAddressesAsync([]));
    }

    private EmailLogEntry LogRow(string recipient, string subject, DateTime createdAtUtc, string outcome)
    {
        var entry = new EmailLogEntry
        {
            Id = Guid.NewGuid(), CreatedAtUtc = createdAtUtc, Source = "Module", TemplateKey = "Generic",
            Recipient = recipient, Subject = subject, Outcome = outcome
        };
        _logIds.Add(entry.Id);
        return entry;
    }

    [Fact]
    public async Task Person_UnknownId_IsNull()
    {
        await using var ctx = fixture.CreateContext();

        Assert.Null(await Sut(ctx).GetPersonAsync(Guid.NewGuid()));
    }

    // ── Paging ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Search_SplitsMatchesAcrossPages_WithTheSameTotalOnEach()
    {
        var marker = Guid.NewGuid().ToString("N");
        var emails = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            var email = $"page-{marker}-{i}@example.test";
            emails.Add(email);
            await SeedSubscriberAsync(email);
        }
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        var firstPage = await sut.SearchAsync(marker, 1, 2);
        var secondPage = await sut.SearchAsync(marker, 2, 2);
        var thirdPage = await sut.SearchAsync(marker, 3, 2);

        Assert.Equal(5, firstPage.Total);
        Assert.Equal(5, secondPage.Total);
        Assert.Equal(5, thirdPage.Total);
        Assert.Equal(2, firstPage.Rows.Count);
        Assert.Equal(2, secondPage.Rows.Count);
        Assert.Single(thirdPage.Rows);

        // No row appears on two pages, and every seeded address appears exactly once overall.
        var seen = firstPage.Rows.Concat(secondPage.Rows).Concat(thirdPage.Rows).Select(r => r.Email).ToList();
        Assert.Equal(emails.Count, seen.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(emails.OrderBy(e => e, StringComparer.Ordinal), seen);
    }

    [Fact]
    public async Task Search_PageBeyondTheLastMatch_ShowsTheLastPage()
    {
        var marker = Guid.NewGuid().ToString("N");
        for (var i = 0; i < 3; i++) await SeedSubscriberAsync($"beyond-{marker}-{i}@example.test");
        await using var ctx = fixture.CreateContext();

        var page = await Sut(ctx).SearchAsync(marker, 5, 2);

        Assert.Equal(2, page.Page);
        Assert.Equal($"beyond-{marker}-2@example.test", Assert.Single(page.Rows).Email);
        Assert.Equal(3, page.Total);
    }

    [Fact]
    public async Task Search_PageBelowOne_ShowsPageOne()
    {
        var marker = Guid.NewGuid().ToString("N");
        await SeedSubscriberAsync($"below-{marker}@example.test");
        await using var ctx = fixture.CreateContext();

        var page = await Sut(ctx).SearchAsync(marker, -3, 2);

        Assert.Equal(1, page.Page);
        Assert.Single(page.Rows);
    }

    [Fact]
    public async Task Search_NoMatches_ReturnsZeroTotal()
    {
        await using var ctx = fixture.CreateContext();

        var page = await Sut(ctx).SearchAsync(Guid.NewGuid().ToString("N"), 1, 20);

        Assert.Empty(page.Rows);
        Assert.Equal(0, page.Total);
    }

    // ── No term: everyone ───────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Search_NoTerm_ListsEveryone_OrderedByEmail_GroupedByAddress(string? term)
    {
        var marker = Guid.NewGuid().ToString("N");
        var first = $"all-{marker}-a@example.test";
        var second = $"all-{marker}-b@example.test";
        var third = $"all-{marker}-c@example.test";
        await SeedSubscriberAsync(third);
        await SeedSubscriberAsync(first);
        await SeedSubscriberAsync(second);
        await SeedSubscriberAsync(second, signedIn: true);
        await using var ctx = fixture.CreateContext();

        var everyone = await Sut(ctx).SearchAsync(term, 1, 100000);

        Assert.True(everyone.Total >= 3);
        var ours = everyone.Rows.Where(r => r.Email.Contains(marker, StringComparison.Ordinal)).Select(r => r.Email).ToList();
        Assert.Equal([first, second, third], ours);
        Assert.Equal(everyone.Rows.Select(r => r.Email).Distinct(StringComparer.Ordinal).Count(), everyone.Rows.Count);
    }

    [Fact]
    public async Task Search_NoTerm_PagesTheWholeTable_WithTheSameTotalOnEachPage()
    {
        var marker = Guid.NewGuid().ToString("N");
        for (var i = 0; i < 5; i++) await SeedSubscriberAsync($"every-{marker}-{i}@example.test");
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        var firstPage = await sut.SearchAsync(null, 1, 2);
        var secondPage = await sut.SearchAsync(null, 2, 2);

        Assert.True(firstPage.Total >= 5);
        Assert.Equal(firstPage.Total, secondPage.Total);
        Assert.Equal(2, firstPage.Rows.Count);
        Assert.Equal(2, secondPage.Rows.Count);
        Assert.Empty(firstPage.Rows.Select(r => r.Email).Intersect(secondPage.Rows.Select(r => r.Email)));
    }
}
