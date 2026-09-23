using System.Text;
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
    }

    private MailingListAdminService Sut(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) => new(ctx);

    private async Task<Guid> NewListAsync()
    {
        await using var ctx = fixture.CreateContext();
        var id = await Sut(ctx).CreateAsync($"list-{Guid.NewGuid():N}"[..28], "KS4 updates", "About KS4", "admin");
        _listIds.Add(id!.Value);
        return id.Value;
    }

    private async Task AddMemberAsync(
        Guid listId, string? organisation = "Test School", bool confirmed = true, bool suppressed = false)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, EmailNormalised = $"{id:N}@school.test", Origin = "Anonymous",
            OrganisationName = organisation,
            ConfirmedAtUtc = confirmed ? DateTime.UtcNow : null,
            SuppressedAtUtc = suppressed ? DateTime.UtcNow : null,
            CreatedAtUtc = DateTime.UtcNow
        });
        ctx.ListSubscriptions.Add(new ListSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = id, MailingListId = listId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    // ── Management ──────────────────────────────────────────────────────────

    [Fact]
    public async Task CreatingAList_NormalisesTheKey()
    {
        await using var ctx = fixture.CreateContext();
        var id = await Sut(ctx).CreateAsync("KS4 Updates 2026", "KS4 updates", null, "admin");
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

    [Fact]
    public async Task TheExportCarriesAHeaderRowAndOneRowPerMember()
    {
        var listId = await NewListAsync();
        await AddMemberAsync(listId);
        await AddMemberAsync(listId);
        await using var ctx = fixture.CreateContext();

        var csv = Encoding.UTF8.GetString(await Sut(ctx).ExportCsvAsync(listId, new MailingListMemberFilter()));
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.StartsWith("Email,Name,Organisation", lines[0].TrimStart('﻿'));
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
            await Sut(ctx).ExportCsvAsync(listId, new MailingListMemberFilter { OnlyMailable = false }));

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
}
