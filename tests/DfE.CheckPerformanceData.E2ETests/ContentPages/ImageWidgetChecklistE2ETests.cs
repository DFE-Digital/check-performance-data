using System.Net;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;

namespace DfE.CheckPerformanceData.E2ETests.ContentPages;

// The Image widget next to other content: on one page with an Email sign-up widget (step 89),
// and as text that the site search finds (step 91). The pages have unique paths and are deleted
// again. The image is the shared sample from the development data, which is only chosen.
[Trait("Category", "FullRegression")]
[Collection("E2E")]
public sealed class ImageWidgetChecklistE2ETests(PlaywrightFixture fixture) : SeedingPageTest(fixture)
{
    private const string SampleImageId = "00000000-cd94-4a01-8f01-0000000e0201";
    private readonly List<Guid> _pages = [];

    public override async Task DisposeAsync()
    {
        try
        {
            for (var i = _pages.Count - 1; i >= 0; i--)
                await CmsSeedHelpers.TryDeletePageAsync(Fixture.SeedClient, _pages[i]);
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(Fixture);
            await base.DisposeAsync();
        }
    }

    private async Task<(Guid Id, string Url)> CreatePageAsync(string prefix)
    {
        var segment = $"{prefix}-{Guid.NewGuid():N}";
        var id = await CmsSeedHelpers.CreatePageNodeAsync(Fixture.SeedClient, FixtureContent.RootId, "content", segment, "E2E image checklist");
        _pages.Add(id);
        return (id, $"{FixtureContent.RootPath}/{segment}");
    }

    private Task SetImageAsync(Guid pageId, string path, string alt) =>
        CmsSeedHelpers.UpdateWidgetAsync(Fixture.SeedClient, pageId, path, "image",
            new Dictionary<string, string> { ["mediaId"] = SampleImageId, ["alt"] = alt, ["width"] = "full" });

    // Checklist step 89.
    [Fact]
    public async Task AnImageWidgetAndAnEmailSignUpWidgetOnOnePage_BothSaveInTheEditor_AndBothShowOnThePage()
    {
        var alt = "Pupils reading " + Guid.NewGuid().ToString("N")[..8];
        var (pageId, url) = await CreatePageAsync("e2e-image-signup");
        await CmsSeedHelpers.AddWidgetAsync(Fixture.SeedClient, pageId, "0.0", "image");
        await SetImageAsync(pageId, "0.0", alt);
        await CmsSeedHelpers.AddWidgetAsync(Fixture.SeedClient, pageId, "0.1", "subscribe");

        var adminCookie = await AuthHelpers.ImpersonateAsAdminAsync(Fixture);
        var eq = adminCookie!.IndexOf((char)61);
        await Context.AddCookiesAsync([new Microsoft.Playwright.Cookie { Name = adminCookie[..eq], Value = adminCookie[(eq + 1)..], Url = Fixture.BaseUrl }]);

        // Both edit forms open, and each saves without an error.
        foreach (var path in new[] { "0.0", "0.1" })
        {
            await Page.GotoAsync($"{Fixture.BaseUrl}/admin/pages/{pageId}/edit");
            var widget = Page.Locator($"[id='widget-{path}']");
            await widget.Locator("summary").First.ClickAsync();
            if (path == "0.0")
                await Expect(widget.Locator("[id='wf-alt-0.0']")).ToHaveValueAsync(alt);
            else
                await Expect(widget.Locator("[data-cpb-subscribe-mode]")).ToBeVisibleAsync();
            await widget.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
            await Page.WaitForLoadStateAsync(LoadState.DOMContentLoaded);
            await Expect(Page.Locator(".govuk-error-summary")).ToHaveCountAsync(0);
        }

        await CmsSeedHelpers.PublishDraftAsync(Fixture.SeedClient, pageId);

        await Page.GotoAsync($"{Fixture.BaseUrl}{url}");
        await Expect(Page.Locator("main figure.app-image img")).ToHaveAttributeAsync("alt", alt);
        await Expect(Page.Locator(".cpb-content form[action='/notifications/page/follow']").First).ToBeVisibleAsync();
    }

    // Checklist step 91: the image's alt text is part of the page's search body.
    [Fact]
    public async Task APublishedPageWithAnImage_IsFoundBySearchingForItsAltText()
    {
        // Lowercase hex: one search token, and no stop word.
        var token = "cypdalt" + Guid.NewGuid().ToString("N")[..12].ToLowerInvariant();
        var (pageId, url) = await CreatePageAsync("e2e-image-alt");
        await CmsSeedHelpers.AddWidgetAsync(Fixture.SeedClient, pageId, "0.0", "image");
        await SetImageAsync(pageId, "0.0", $"Pupils reading in the {token} library");
        await CmsSeedHelpers.SaveDraftAsync(Fixture.SeedClient, pageId);
        await CmsSeedHelpers.PublishDraftAsync(Fixture.SeedClient, pageId);

        var response = await Fixture.SeedClient.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"{Fixture.BaseUrl}/search?q={token}"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains($"href=\"{url}\"", await response.Content.ReadAsStringAsync());
    }
}
