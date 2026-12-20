using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Web.Controllers.ViewModels;

namespace DfE.CheckPerformanceData.IntegrationTests.Settings;

// A refused setting value comes back as a GOV.UK error: a summary that links to the field, and an
// error message on the field itself.
public sealed class AdminSettingsErrorRenderTests
{
    private static Task<string> RenderAsync(bool withError) =>
        AdminPageRenderer.RenderAsync(
            "/Views/Admin/Settings/Index.cshtml",
            new AdminSettingsViewModel
            {
                Settings =
                [
                    new SettingViewItem(SettingKeys.NotificationsDigestHour, "The hour.", "8", "8", true, SettingKind.Int),
                    new SettingViewItem(SettingKeys.NotificationsDigestWeekday, "The day.", "1", "1", true, SettingKind.Int)
                ],
                SortDirection = SettingSortDirection.KeyAscending
            },
            "/admin/settings",
            beforeRender: (_, tempData) =>
            {
                if (withError)
                {
                    tempData["SettingsError"] = "Enter a whole number from 0 to 23 for the hour";
                    tempData["SettingsErrorKey"] = SettingKeys.NotificationsDigestHour;
                }

                return Task.CompletedTask;
            });

    [Fact]
    public async Task ARefusedValue_LinksFromTheSummaryToTheField_AndMarksTheField()
    {
        var html = await RenderAsync(withError: true);

        Assert.Contains(
            "<a href=\"#setting-notifications-digesthour\">Enter a whole number from 0 to 23 for the hour</a>", html);
        Assert.Contains("id=\"setting-notifications-digesthour-error\"", html);
        Assert.Matches(
            "<input class=\"govuk-input govuk-input--width-10 govuk-input--error\" id=\"setting-notifications-digesthour\"[^>]*aria-describedby=\"setting-notifications-digesthour-error\"",
            html);
        Assert.DoesNotContain("id=\"setting-notifications-digestweekday-error\"", html);
        Assert.StartsWith("Error: ", System.Text.RegularExpressions.Regex.Match(html, "<title[^>]*>([^<]*)</title>").Groups[1].Value.Trim());
    }

    [Fact]
    public async Task WithNoError_NoFieldIsMarked()
    {
        var html = await RenderAsync(withError: false);

        Assert.DoesNotContain("govuk-input--error", html);
        Assert.DoesNotContain("govuk-error-summary", html);
    }
}
