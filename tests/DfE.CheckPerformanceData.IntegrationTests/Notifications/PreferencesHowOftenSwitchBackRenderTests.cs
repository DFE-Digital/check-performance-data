using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Analytics;
using DfE.CheckPerformanceData.Web.Models.Notifications;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// A person who changes from a summary back to "Immediately" still gets the changes that already
// wait for their summary, in one last summary email. The "How often" choice tells them so.
public sealed class PreferencesHowOftenSwitchBackRenderTests
{
    private const string LastSummary =
        "Changes that are already waiting for your summary still come in one last summary email.";

    private static Task<string> RenderAsync(string cadence) =>
        MessagesInboxTests.RenderViewAsync("/Views/Notifications/Index.cshtml", new NotificationPreferencesViewModel
        {
            Email = "head@school.test",
            SendTime = new DigestSendTimeText("at 8am", "on Mondays at 8am"),
            Preferences = new SubscriptionPreferences
            {
                Pages = [], Lists = [], HasAnySubscription = true, Cadence = cadence
            }
        });

    [Theory]
    [InlineData(DigestCadence.Daily)]
    [InlineData(DigestCadence.Weekly)]
    public async Task APersonOnASummary_IsToldThatWaitingChangesStillCome(string cadence)
    {
        var html = await RenderAsync(cadence);

        var hint = System.Text.RegularExpressions.Regex.Match(
            html, "<div id=\"cadence-immediate-hint\"[^>]*>([^<]*)</div>").Groups[1].Value;
        Assert.Contains(LastSummary, hint);
    }

    [Fact]
    public async Task APersonOnImmediate_IsNotToldAboutALastSummary()
    {
        var html = await RenderAsync(DigestCadence.Immediate);

        Assert.DoesNotContain(LastSummary, html);
    }
}
