using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;

namespace DfE.CheckPerformanceData.E2ETests.Admin;

// The development-only replacement for the impersonated user's address: set from Email settings,
// it becomes the address the impersonated session is known by everywhere (here, the page that
// tells someone where their email updates go), and removing it puts the synthetic address of the
// impersonated role (here admin) back.
[Collection("E2E")]
public sealed class ImpersonationEmailTests(PlaywrightFixture fixture) : PageTest
{
    private const string SyntheticEmail = "dev-impersonation-admin@education.gov.uk";
    private const string Replacement = "e2e-impersonation@example.org";

    private readonly PlaywrightFixture _fixture = fixture;

    [Fact]
    public async Task ReplacingTheAddress_ChangesWhereTheImpersonatedUsersEmailsGo_UntilItIsRemoved()
    {
        try
        {
            await AuthHelpers.ImpersonateAsAdminAsync(_fixture);
            var cookie = _fixture.SeedClient.ImpersonationCookieHeader;
            if (!string.IsNullOrEmpty(cookie))
            {
                var parts = cookie.Split('=', 2);
                await Page.Context.AddCookiesAsync([new Cookie { Name = parts[0], Value = parts[1], Url = _fixture.BaseUrl }]);
            }

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/settings");
            await Page.GetByRole(AriaRole.Link, new() { Name = "Change impersonation email address" }).ClickAsync();

            await Page.Locator("#Email").FillAsync("not-an-email");
            await Page.GetByRole(AriaRole.Button, new() { Name = "Save email address" }).ClickAsync();
            await Expect(Page.Locator(".govuk-error-summary")).ToContainTextAsync("correct format");

            await Page.Locator("#Email").FillAsync(Replacement);
            await Page.GetByRole(AriaRole.Button, new() { Name = "Save email address" }).ClickAsync();

            await Page.WaitForURLAsync("**/admin/notifications/settings");
            await Expect(Page.Locator(".govuk-notification-banner--success")).ToContainTextAsync(Replacement);

            await Page.GotoAsync($"{_fixture.BaseUrl}/notifications");
            await Expect(Page.Locator("main")).ToContainTextAsync($"These go to {Replacement}");

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/settings/impersonation-email");
            await Page.GetByRole(AriaRole.Button, new() { Name = $"Go back to {SyntheticEmail}" }).ClickAsync();
            await Page.WaitForURLAsync("**/admin/notifications/settings");

            await Page.GotoAsync($"{_fixture.BaseUrl}/notifications");
            await Expect(Page.Locator("main")).ToContainTextAsync($"These go to {SyntheticEmail}");
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    // The replacement address is a cookie, so it belongs to the browser that set it: a second,
    // separate browser context signed in as the same impersonated admin still gets the synthetic one.
    [Fact]
    public async Task TheReplacement_IsPerBrowser_ASecondBrowserContextDoesNotSeeIt()
    {
        IBrowserContext? other = null;
        try
        {
            await AuthHelpers.ImpersonateAsAdminAsync(_fixture);
            var cookie = _fixture.SeedClient.ImpersonationCookieHeader;
            Assert.False(string.IsNullOrEmpty(cookie));
            var parts = cookie!.Split('=', 2);
            var impersonation = new Cookie { Name = parts[0], Value = parts[1], Url = _fixture.BaseUrl };
            await Page.Context.AddCookiesAsync([impersonation]);

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/settings/impersonation-email");
            await Page.Locator("#Email").FillAsync(Replacement);
            await Page.GetByRole(AriaRole.Button, new() { Name = "Save email address" }).ClickAsync();
            await Page.WaitForURLAsync("**/admin/notifications/settings");

            await Page.GotoAsync($"{_fixture.BaseUrl}/notifications");
            await Expect(Page.Locator("main")).ToContainTextAsync($"These go to {Replacement}");

            other = await Browser.NewContextAsync();
            await other.AddCookiesAsync([impersonation]);
            var second = await other.NewPageAsync();
            await second.GotoAsync($"{_fixture.BaseUrl}/notifications");
            await Expect(second.Locator("main")).ToContainTextAsync($"These go to {SyntheticEmail}");
            await Expect(second.Locator("main")).Not.ToContainTextAsync(Replacement);
        }
        finally
        {
            if (other is not null)
            {
                await other.CloseAsync();
            }

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/settings/impersonation-email");
            var back = Page.GetByRole(AriaRole.Button, new() { Name = $"Go back to {SyntheticEmail}" });
            if (await back.CountAsync() > 0)
            {
                await back.ClickAsync();
                await Page.WaitForURLAsync("**/admin/notifications/settings");
            }

            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }
}
