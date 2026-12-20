using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Analytics;
using DfE.CheckPerformanceData.Web.Models.Notifications;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// The preferences page shows when a person signed up. Dates are stored in UTC and shown in UK
// time, so a sign-up just after midnight in summer shows the UK day, not the UTC one.
public sealed class PreferencesDatesRenderTests
{
    // 23:30 UTC on 30 June is 00:30 British Summer Time on 1 July.
    private static readonly DateTime JustBeforeMidnightUtc = new(2026, 6, 30, 23, 30, 0, DateTimeKind.Utc);

    private static Task<string> RenderAsync() =>
        MessagesInboxTests.RenderViewAsync("/Views/Notifications/Index.cshtml", new NotificationPreferencesViewModel
        {
            Email = "head@school.test",
            SendTime = new DigestSendTimeText("at 8am", "on Mondays at 8am"),
            Preferences = new SubscriptionPreferences
            {
                Pages = [new FollowedPage(Guid.NewGuid(), "KS4 guidance", "guidance/ks4", JustBeforeMidnightUtc)],
                Lists = [new JoinedList(Guid.NewGuid(), "news", "News", JustBeforeMidnightUtc)],
                HasAnySubscription = true,
                Cadence = "Immediate"
            }
        });

    [Fact]
    public async Task ASignUpJustAfterMidnightInSummer_ShowsTheUkDay()
    {
        var html = await RenderAsync();

        Assert.Equal(2, Regex.Matches(html, "1 July 2026").Count);
        Assert.DoesNotContain("30 June 2026", html);
    }

    [Fact]
    public async Task EachElementHasOneDataModuleAttribute()
    {
        var html = await RenderAsync();

        foreach (var tag in Regex.Matches(html, "<[a-z][^>]*>").Select(m => m.Value))
        {
            Assert.True(
                Regex.Matches(tag, "data-module=").Count <= 1,
                $"Duplicate data-module in: {tag}");
        }
    }
}
