using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// What a merge does with the settings on the two rows. A person signs in, and an anonymous row for
/// the same address is folded into the account's own row:
/// - the account keeps its own summary choice (how often), because the account is the row that stays;
/// - a list membership that moves keeps the page it was joined from;
/// - where both rows are on the same list, the account's membership and its source page stay.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class SubscriberReconcilerMergeSettingsTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly string _email = $"merge-{Guid.NewGuid():N}@school.test";
    private readonly string _sub = $"dsi-{Guid.NewGuid():N}";
    private readonly List<Guid> _pageIds = [];
    private readonly List<Guid> _listIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var ids = await ctx.Subscribers
            .Where(s => s.EmailNormalised == _email || s.UserSub == _sub).Select(s => s.Id).ToListAsync();
        await ctx.ListSubscriptions.IgnoreQueryFilters().Where(s => ids.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => ids.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => _listIds.Contains(l.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => _pageIds.Contains(p.Id)).ExecuteDeleteAsync();
    }

    private SubscriberIdentity Identity() => new()
    {
        UserSub = _sub, Email = _email, DisplayName = "Head Teacher", OrganisationName = "Test School", Ukprn = "10001234"
    };

    private async Task<Guid> SubscriberAsync(string? userSub, string cadence)
    {
        var id = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = userSub, EmailNormalised = _email, Origin = userSub is null ? "Anonymous" : "SignedIn",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow, DigestCadence = cadence
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> PageAsync()
    {
        var id = Guid.NewGuid();
        _pageIds.Add(id);
        var slug = id.ToString("N")[..12];
        await using var ctx = fixture.CreateContext();
        ctx.PageNodes.Add(new PageNode
        {
            Id = id, Segment = slug, Path = $"merge-{slug}", Title = "Merge page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> ListAsync()
    {
        var id = Guid.NewGuid();
        _listIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = id, Key = $"merge-{id:N}"[..30], Name = "Merge list", IsActive = true, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task JoinAsync(Guid subscriberId, Guid listId, Guid? sourcePageId)
    {
        await using var ctx = fixture.CreateContext();
        ctx.ListSubscriptions.Add(new ListSubscription
        {
            Id = Guid.NewGuid(), SubscriberId = subscriberId, MailingListId = listId,
            SourcePageNodeId = sourcePageId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    private async Task<ReconcileOutcome> SignInAsync()
    {
        await using var ctx = fixture.CreateContext();
        return await new SubscriberReconciler(ctx, NullLogger<SubscriberReconciler>.Instance).ReconcileAsync(Identity());
    }

    [Theory]
    [InlineData(DigestCadence.Immediate, DigestCadence.Daily, DigestCadence.Daily)]
    [InlineData(DigestCadence.Immediate, DigestCadence.Weekly, DigestCadence.Weekly)]
    [InlineData(DigestCadence.Daily, DigestCadence.Immediate, DigestCadence.Daily)]
    [InlineData(DigestCadence.Weekly, DigestCadence.Daily, DigestCadence.Weekly)]
    [InlineData(DigestCadence.Daily, DigestCadence.Weekly, DigestCadence.Weekly)]
    [InlineData(DigestCadence.Immediate, DigestCadence.Immediate, DigestCadence.Immediate)]
    public async Task Merge_KeepsTheLessFrequentChoice(string accountCadence, string anonymousCadence, string expected)
    {
        var mine = await SubscriberAsync(_sub, accountCadence);
        var anonymous = await SubscriberAsync(null, anonymousCadence);

        Assert.Equal(ReconcileOutcome.Merged, await SignInAsync());

        await using var verify = fixture.CreateContext();
        Assert.False(await verify.Subscribers.AnyAsync(s => s.Id == anonymous));
        Assert.Equal(expected, await verify.Subscribers.Where(s => s.Id == mine).Select(s => s.DigestCadence).SingleAsync());
    }

    [Fact]
    public async Task Merge_AMembershipThatMoves_KeepsThePageItWasJoinedFrom()
    {
        var mine = await SubscriberAsync(_sub, DigestCadence.Immediate);
        var anonymous = await SubscriberAsync(null, DigestCadence.Immediate);
        var list = await ListAsync();
        var page = await PageAsync();
        await JoinAsync(anonymous, list, page);

        Assert.Equal(ReconcileOutcome.Merged, await SignInAsync());

        await using var verify = fixture.CreateContext();
        var membership = await verify.ListSubscriptions.SingleAsync(s => s.MailingListId == list);
        Assert.Equal(mine, membership.SubscriberId);
        Assert.Equal(page, membership.SourcePageNodeId);
    }

    [Fact]
    public async Task Merge_BothOnTheSameList_TheAccountsMembershipAndSourcePageStay()
    {
        var mine = await SubscriberAsync(_sub, DigestCadence.Immediate);
        var anonymous = await SubscriberAsync(null, DigestCadence.Immediate);
        var list = await ListAsync();
        var myPage = await PageAsync();
        var theirPage = await PageAsync();
        await JoinAsync(mine, list, myPage);
        await JoinAsync(anonymous, list, theirPage);

        Assert.Equal(ReconcileOutcome.Merged, await SignInAsync());

        await using var verify = fixture.CreateContext();
        var membership = await verify.ListSubscriptions.SingleAsync(s => s.MailingListId == list);
        Assert.Equal(mine, membership.SubscriberId);
        Assert.Equal(myPage, membership.SourcePageNodeId);
    }
}
