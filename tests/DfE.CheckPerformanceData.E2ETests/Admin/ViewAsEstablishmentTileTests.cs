using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;

namespace DfE.CheckPerformanceData.E2ETests.Admin;

// Checklist step 73: the admin home has a "View as an establishment" tile. An admin follows it,
// picks an establishment from the search, starts viewing as it, and then stops. Viewing is only
// a session flag, so nothing is left behind; the browser context is thrown away with the test.
[Trait("Category", "FullRegression")]
[Collection("E2E")]
public sealed class ViewAsEstablishmentTileTests(PlaywrightFixture fixture) : SeedingPageTest(fixture)
{
    [Fact]
    public async Task TheAdminHomeTile_PicksAnEstablishment_StartsViewingAsIt_AndStops()
    {
        // The test admin session: the dev cookie is refused by the viewer.
        await Context.ClearCookiesAsync();
        var editorCookie = await AuthHelpers.ImpersonateAsEditorAsync(Fixture);
        var eq = editorCookie!.IndexOf((char)61);
        await Context.AddCookiesAsync([new Cookie { Name = editorCookie[..eq], Value = editorCookie[(eq + 1)..], Url = Fixture.BaseUrl }]);
        await Page.GotoAsync($"{Fixture.BaseUrl}/dev/e2e/admin-session");
        await Expect(Page).ToHaveURLAsync(new Regex("/admin/impersonation/?$"));
        await Page.GotoAsync($"{Fixture.BaseUrl}/admin");

        await Page.Locator("#group-impersonation").GetByRole(AriaRole.Link, new() { Name = "View as an establishment", Exact = true }).ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/admin/impersonation/?$"));
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "View as an establishment", Exact = true })).ToBeVisibleAsync();

        await Page.Locator("#establishment-search").FillAsync("school");
        var option = Page.Locator("#establishment-search__listbox li[role='option']").First;
        await Expect(option).ToBeVisibleAsync();
        await option.ClickAsync();
        await Expect(Page.Locator("#Laestab")).Not.ToHaveValueAsync("");
        await Expect(Page.Locator("#Urn")).Not.ToHaveValueAsync("");

        await Page.GetByRole(AriaRole.Button, new() { Name = "Continue to choose where to start" }).ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/admin/impersonation/choices"));
        await Page.GetByRole(AriaRole.Button, new() { Name = "Go to establishment home page" }).ClickAsync();

        var banner = Page.Locator("section.impersonation-banner");
        await Expect(banner).ToBeVisibleAsync();
        await Expect(banner).ToContainTextAsync("Read-only impersonation");

        await banner.GetByRole(AriaRole.Button, new() { Name = "Exit impersonation" }).ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/admin/?$"));
        await Expect(Page.Locator("section.impersonation-banner")).ToHaveCountAsync(0);
    }
}
