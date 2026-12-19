using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Values the app accepts fit the columns that store them: a rule names a list by a key as long as
/// any list key, and a send stores a rendered subject however long the page title made it.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class NotificationColumnFitTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly List<Guid> _ruleIds = [];
    private readonly List<Guid> _pageIds = [];
    private readonly List<Guid> _subscriberIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.NotificationRules.Where(r => _ruleIds.Contains(r.Id)).ExecuteDeleteAsync();
        var sendIds = await ctx.NotificationSends
            .Where(s => s.PageNodeId != null && _pageIds.Contains(s.PageNodeId.Value)).Select(s => s.Id).ToListAsync();
        await ctx.NotificationSendRecipients.Where(r => sendIds.Contains(r.NotificationSendId)).ExecuteDeleteAsync();
        await ctx.NotificationSends.Where(s => sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => _pageIds.Contains(p.Id)).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task ARule_CanNameAListKeyOfTheLongestAllowedLength()
    {
        var listKey = new string('k', MailingListKey.MaxLength - 32) + Guid.NewGuid().ToString("N");
        Assert.Equal(MailingListKey.MaxLength, listKey.Length);
        var id = Guid.NewGuid();
        _ruleIds.Add(id);

        await using (var ctx = fixture.CreateContext())
        {
            ctx.NotificationRules.Add(new NotificationRule
            {
                Id = id, Key = $"fit-{id:N}", Name = "Welcome on join", Trigger = "ListJoined",
                ScopeListKey = listKey, EmailTemplateKey = "list-welcome", Audience = "Joiner",
                IsEnabled = false, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }

        await using var read = fixture.CreateContext();
        Assert.Equal(listKey, await read.NotificationRules.Where(r => r.Id == id).Select(r => r.ScopeListKey).SingleAsync());
    }

    [Fact]
    public async Task APageChangeSend_StoresARenderedSubjectLongerThanTheColumn_CutToFit()
    {
        var pageId = Guid.NewGuid();
        _pageIds.Add(pageId);
        var subscriberId = Guid.NewGuid();
        _subscriberIds.Add(subscriberId);
        await using (var ctx = fixture.CreateContext())
        {
            var slug = pageId.ToString("N")[..12];
            ctx.PageNodes.Add(new PageNode
            {
                Id = pageId, Segment = slug, Path = $"column-fit-{slug}", Title = "Column fit page",
                PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
            });
            ctx.Subscribers.Add(new Subscriber
            {
                Id = subscriberId, UserSub = $"dsi-{subscriberId:N}", EmailNormalised = $"{subscriberId:N}@school.test",
                Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
            });
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = subscriberId, PageNodeId = pageId, CreatedAtUtc = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();
        }

        // What "Updated: {{PageTitle}}" renders to when the page has a very long title.
        var subject = "Updated: " + new string('t', NotificationSubject.MaxLength + 100);

        Guid sendId;
        await using (var ctx = fixture.CreateContext())
        {
            sendId = (await new NotificationOutbox(ctx).EnqueuePageChangeAsync(
                pageId, subject, null, "editor", null, pageNodeVersionId: Guid.NewGuid()))!.Value;
        }

        await using var read = fixture.CreateContext();
        var stored = await read.NotificationSends.Where(s => s.Id == sendId).Select(s => s.Subject).SingleAsync();
        Assert.Equal(subject[..NotificationSubject.MaxLength], stored);
    }
}
