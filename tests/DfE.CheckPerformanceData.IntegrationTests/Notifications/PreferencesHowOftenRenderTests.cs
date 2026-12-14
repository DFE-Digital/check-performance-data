using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Analytics;
using DfE.CheckPerformanceData.Web.Models.Notifications;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// The "How often" choice on both preferences pages, through the real Razor view engine.
public sealed class PreferencesHowOftenRenderTests
{
    private static readonly DigestSendTimeText SendTime = new("at 8am", "on Mondays at 8am");

    private static Task<string> RenderIndexAsync(string cadence, bool hasSubscription = true) =>
        MessagesInboxTests.RenderViewAsync("/Views/Notifications/Index.cshtml", new NotificationPreferencesViewModel
        {
            Email = "head@school.test",
            SendTime = SendTime,
            Preferences = new SubscriptionPreferences
            {
                Pages = [], Lists = [], HasAnySubscription = hasSubscription, Cadence = cadence
            }
        });

    [Theory]
    [InlineData("Immediate", "cadence-immediate")]
    [InlineData("Daily", "cadence-daily")]
    [InlineData("Weekly", "cadence-weekly")]
    public async Task Preferences_ShowsHowOftenRadios_WithTheCurrentChoiceChecked(string cadence, string checkedId)
    {
        var html = await RenderIndexAsync(cadence);

        Assert.Contains("How often do you want emails about pages?", html);
        Assert.Contains("action=\"/notifications/how-often\"", html);
        Assert.Contains("__RequestVerificationToken", html);
        Assert.Contains("Immediately each time a page changes", html);
        Assert.Contains("Daily summary", html);
        Assert.Contains("Weekly summary", html);
        Assert.Contains("One email at 8am", html);
        Assert.Contains("One email on Mondays at 8am", html);
        Assert.Contains("welcome and confirmation emails always go at once", html);
        foreach (var id in new[] { "cadence-immediate", "cadence-daily", "cadence-weekly" })
        {
            Assert.Contains($"<label class=\"govuk-label govuk-radios__label\" for=\"{id}\"", html);
            var input = System.Text.RegularExpressions.Regex.Match(html, $"<input[^>]*id=\"{id}\"[^>]*>").Value;
            Assert.Equal(id == checkedId, input.Contains("checked"));
        }
    }

    [Fact]
    public async Task Preferences_ShowsHowOftenAboveStopAllEmails()
    {
        var html = await RenderIndexAsync("Immediate");

        Assert.True(html.IndexOf("How often do you want", StringComparison.Ordinal)
                    < html.IndexOf("Stop all emails", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Preferences_NoSubscriptions_HidesHowOften()
    {
        var html = await RenderIndexAsync("Immediate", hasSubscription: false);

        Assert.DoesNotContain("How often do you want", html);
        Assert.DoesNotContain("/notifications/how-often", html);
    }

    [Fact]
    public async Task TokenPreferences_ShowsHowOftenRadios()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/TokenPreferences.cshtml",
            new TokenPreferencesViewModel
            {
                Token = "tok123", SendTime = SendTime,
                Preferences = new TokenPreferences([], [], "Weekly")
            });

        Assert.Contains("How often do you want emails about pages?", html);
        Assert.Contains("action=\"/notifications/preferences/tok123/how-often\"", html);
        var weekly = System.Text.RegularExpressions.Regex.Match(html, "<input[^>]*id=\"cadence-weekly\"[^>]*>").Value;
        Assert.Contains("checked", weekly);
    }

    [Fact]
    public async Task TokenPreferences_ExpiredLink_ShowsNoHowOften()
    {
        var html = await MessagesInboxTests.RenderViewAsync("/Views/Notifications/TokenPreferences.cshtml",
            new TokenPreferencesViewModel { Token = "bad", SendTime = SendTime, Preferences = null });

        Assert.DoesNotContain("How often", html);
    }
}
