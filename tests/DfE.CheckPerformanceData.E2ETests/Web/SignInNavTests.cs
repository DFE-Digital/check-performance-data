using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;
using DfE.CheckPerformanceData.E2ETests.Retrying;

namespace DfE.CheckPerformanceData.E2ETests.Web;

// Coverage for the split-button sign-in cluster in _Layout.cshtml:
// anonymous → dropdown → sign in as one admin role → the admin page with a Sign out link.
//
// The unit-level LayoutRenderTests pin the Razor source (the branches exist).
// This test runs the same scenarios through real HTTP + Chromium to catch
// regressions where the branches exist but the integration is wrong — e.g. the
// dropdown JS doesn't toggle, or the role sign-in does not create a session.
[Trait("Category", "Smoke")]
[Collection("E2E")]
public sealed class SignInNavTests(PlaywrightFixture fixture) : PageTest
{
    private readonly PlaywrightFixture _fixture = fixture;

    // Cold-start timing flake: the first navigation on a fresh Chromium can leave
    // StabiliseAsync's WaitForLoadStateAsync(Load) waiting on a load transition that
    // already fired (Playwright logs "NetworkIdle event fired" then times out at 30s).
    // The app and flow are correct — verified via HTTP and a live browser, where load
    // fires in <200ms — so retry the whole scenario, matching the suite's xRetry
    // convention (see GovUkAssetsTests) rather than masking a product defect.
    [RetryFact]
    public async Task SignInCluster_SignsInAsAnAdminRole_FromTheDropdown()
    {
        try
        {
            await Page.GotoAsync($"{_fixture.BaseUrl}/");

            // 1. Anonymous: "Sign in" link visible, caret button visible, dropdown hidden.
            var signInLi = Page.Locator(".sign-in-nav-item");
            await Expect(signInLi).ToContainTextAsync("Sign in");

            var toggle = Page.Locator(".sign-in-nav-item__toggle");
            await Expect(toggle).ToBeVisibleAsync();

            var menu = Page.Locator("#sign-in-dropdown-menu");
            await Expect(menu).ToBeHiddenAsync();

            // 2. Click caret → dropdown opens with one sign-in for each admin role (#931).
            await toggle.ClickAsync();
            await Expect(menu).ToBeVisibleAsync();
            foreach (var role in new[] { "Super Admin", "Content Admin", "Ops Admin", "Support Admin" })
                await Expect(menu).ToContainTextAsync($"As {role}");

            // 3. Click "As Content Admin" → a real cookie session with that role, on /admin.
            await menu.Locator("a", new() { HasTextString = "As Content Admin" }).ClickAsync();
            await Page.StabiliseAsync();
            Assert.EndsWith("/admin", new Uri(Page.Url).AbsolutePath);

            // 4. The session is a real cookie session, so sign-out goes through DfE Sign-in, and
            //    the dev menu is gone.
            var signOutLink = Page.Locator(".sign-in-nav-item a").First;
            await Expect(signOutLink).ToHaveTextAsync("Sign out");
            await Expect(signOutLink).ToHaveAttributeAsync("href", "/Account/DfeSignOut");
            await Expect(Page.Locator(".sign-in-nav-item__toggle")).ToHaveCountAsync(0);
        }
        finally
        {
            // Restore the fixture-level editor cookie so subsequent tests in the
            // collection can still seed. ImpersonateAsEditorAsync overwrites both the
            // server cookie and the fixture SeedClient's impersonation cookie that
            // every seed HttpClient request consults. Calling
            // ClearImpersonationAsync here would null that cookie and break every
            // editor-gated seed call in the rest of the suite.
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }
}
