using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Web.Models.Notifications;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Renders the two places a suppression is described in words: the administrator's suppressed
/// addresses page, and the notification preferences page the affected person sees. Each message
/// is an exact sentence, so the assertions compare collapsed visible text rather than fragments.
/// </summary>
public sealed class SuppressionMessageRenderTests
{
    private static string VisibleText(string html) =>
        Regex.Replace(Regex.Replace(html, "<[^>]+>", " "), @"\s+", " ").Trim();

    private static SuppressionsIndexViewModel AdminModel(int addresses, int manual) => new()
    {
        Rows = new AdminListPage<SuppressedRowViewModel>(
        [
            new SuppressedRowViewModel
            {
                SubscriberId = Guid.NewGuid(), Email = "a@example.test", ReasonText = "Bounced",
                SuppressedAtUtc = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc), SignedIn = false
            }
        ], Total: addresses, Page: 1, PageSize: 25),
        AddressCount = addresses, ManualCount = manual
    };

    [Theory]
    [InlineData(5, 0, "5 addresses suppressed.")]
    [InlineData(1, 0, "1 address suppressed.")]
    [InlineData(5, 2, "5 addresses suppressed (2 turned off manually).")]
    public async Task AdminPage_CountSentence_EndsWithTheFullStopRightAfterTheLastWord(
        int addresses, int manual, string expected)
    {
        var html = await RazorPartialRenderer.RenderAsync(
            "/Views/NotificationSuppressions/Index.cshtml", AdminModel(addresses, manual));

        Assert.Contains(expected, VisibleText(html));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AdminPage_ShowsTheLiftLink_OnlyWhenTheUserCanLift(bool canLift)
    {
        var html = await RazorPartialRenderer.RenderAsync(
            "/Views/NotificationSuppressions/Index.cshtml", AdminModel(1, 0) with { CanLift = canLift });

        Assert.Equal(canLift, html.Contains("/lift\""));
    }

    // The confirmation posts the address it showed, so a lift is refused if the row changed.
    [Fact]
    public async Task ConfirmLift_PostsTheAddressItShowed()
    {
        var html = await RazorPartialRenderer.RenderAsync(
            "/Views/NotificationSuppressions/ConfirmLift.cshtml",
            new ConfirmLiftViewModel
            {
                SubscriberId = Guid.NewGuid(), Email = "shown@school.test", ReasonText = "Bounced",
                SuppressedAtUtc = DateTime.UtcNow
            });

        Assert.Contains("<input type=\"hidden\" name=\"expectedEmail\" value=\"shown@school.test\" />", html);
    }

    private static NotificationPreferencesViewModel PreferencesModel(string? reason) => new()
    {
        Email = "person@example.test",
        Preferences = new SubscriptionPreferences
        {
            Pages = [], Lists = [], HasAnySubscription = true,
            SuppressedAtUtc = DateTime.UtcNow, SuppressedEmail = "person@example.test", SuppressionReason = reason
        }
    };

    [Fact]
    public async Task PreferencesPage_AfterAManualTurnOff_SaysAnAdministratorTurnedEmailOff_NotThatDeliveryFailed()
    {
        var html = await RazorPartialRenderer.RenderAsync(
            "/Views/Notifications/Index.cshtml", PreferencesModel(SuppressionReasons.Manual), signedIn: true);

        var text = VisibleText(html);
        Assert.Contains("An administrator has turned off email notifications for person@example.test.", text);
        Assert.DoesNotContain("We could not deliver email", text);
    }

    [Theory]
    [InlineData(SuppressionReasons.PermanentFailure)]
    [InlineData(SuppressionReasons.RepeatedTemporaryFailure)]
    [InlineData(null)]
    public async Task PreferencesPage_AfterADeliveryFailure_SaysWeCouldNotDeliver_NotThatAnAdministratorActed(string? reason)
    {
        var html = await RazorPartialRenderer.RenderAsync(
            "/Views/Notifications/Index.cshtml", PreferencesModel(reason), signedIn: true);

        var text = VisibleText(html);
        Assert.Contains("We could not deliver email to person@example.test. Your email notifications are paused.", text);
        Assert.DoesNotContain("An administrator has turned off", text);
    }
}
