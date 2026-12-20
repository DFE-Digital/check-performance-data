using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Web.Models.NotifySettings;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The sending switch says how many emails wait, because turning sending on sends them all at once.
/// </summary>
public sealed class NotifySendingViewRenderTests
{
    private static Task<string> RenderAsync(int waiting) => AdminPageRenderer.RenderAsync(
        "/Views/NotifySettings/Sending.cshtml",
        new NotifySendingFormModel { Version = 1, SendingEnabled = false, WaitingEmails = waiting },
        "/admin/notifications/settings/sending");

    [Fact]
    public async Task WithEmailsWaiting_SaysHowManyGoAtOnce_AndLinksToTheSendHistory()
    {
        var html = await RenderAsync(1234);

        Assert.Contains("1,234 emails are waiting to be sent.", html);
        Assert.Contains("they all go out at once", html);
        Assert.Contains("href=\"/admin/notifications/sends\"", html);
    }

    [Fact]
    public async Task WithOneEmailWaiting_UsesTheSingular()
    {
        var html = await RenderAsync(1);

        Assert.Contains("1 email is waiting to be sent.", html);
    }

    [Fact]
    public async Task WithNothingWaiting_SaysNothing()
    {
        var html = await RenderAsync(0);

        Assert.DoesNotContain("data-testid=\"waiting-emails\"", html);
    }
}
