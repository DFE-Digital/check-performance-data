using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The join-a-list POST from a form that names no source page. The answer must still be the same
/// for a known and an unknown address. A repeat request with no source page replaces the page that
/// the first request parked on the live confirm link, so the membership does not record a page
/// the person did not join from.
/// </summary>
public sealed partial class OpenSignupResponseParityTests
{
    [Fact]
    public async Task WithNoSourcePage_KnownAndUnknownAddresses_GetTheSameResponse()
    {
        var confirmedOnList = NewAddress();
        await SeedAsync(new Subscriber
        {
            Id = Guid.NewGuid(), UserSub = $"dsi-{Guid.NewGuid():N}", EmailNormalised = confirmedOnList,
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        }, onList: true);

        var suppressed = NewAddress();
        await SeedAsync(new Subscriber
        {
            Id = Guid.NewGuid(), EmailNormalised = suppressed, Origin = "Anonymous",
            CreatedAtUtc = DateTime.UtcNow, SuppressedAtUtc = DateTime.UtcNow,
            SuppressionReason = "permanent-failure"
        });

        var pendingFromAPage = NewAddress();
        await PostAsync(pendingFromAPage);

        var baseline = await PostAsync(NewAddress(), fromAPage: false);
        Assert.Equal($"/notifications/lists/{_listKey}/check-your-email", baseline.View);
        Assert.Contains("no-store", baseline.CacheControl);

        Assert.Equal(baseline, await PostAsync(confirmedOnList, fromAPage: false));
        Assert.Equal(baseline, await PostAsync(suppressed, fromAPage: false));
        Assert.Equal(baseline, await PostAsync(pendingFromAPage, fromAPage: false));
    }

    [Fact]
    public async Task ASecondRequestWithNoSourcePage_LeavesThePageParkedByTheFirst()
    {
        var address = NewAddress();

        await PostAsync(address);
        await using (var afterFirst = fixture.CreateContext())
        {
            var parked = await ConfirmLinksAsync(afterFirst, address);
            Assert.Equal(_pageId, Assert.Single(parked).PendingSourcePageNodeId);
        }

        await PostAsync(address, fromAPage: false);

        await using var verify = fixture.CreateContext();
        var links = await ConfirmLinksAsync(verify, address);
        Assert.NotEmpty(links);
        Assert.All(links, t => Assert.Equal(_pageId, t.PendingSourcePageNodeId));
    }

    private Task<List<SubscriberToken>> ConfirmLinksAsync(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, string address) =>
        ctx.SubscriberTokens.AsNoTracking()
            .Where(t => t.Subscriber.EmailNormalised == address && t.MailingListId == _listId
                        && t.Scope == nameof(SubscriberTokenScope.ConfirmAddress))
            .ToListAsync();
}
