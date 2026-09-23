using System.Net;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;

namespace DfE.CheckPerformanceData.E2ETests.Admin;

// The email template admin area, end to end: the seeded system templates are visible, an
// unprivileged role is refused, saving an invalid placeholder shows the error and changes
// nothing, and the preview page renders. Deliberately exercises the mailing-list confirmation
// template rather than page-changed, and never publishes — publishing changes state other E2E
// flows (and the outbox drain) rely on, and is already covered by unit and integration tests.
[Collection("E2E")]
public sealed class EmailTemplateAdminTests(PlaywrightFixture fixture) : PageTest
{
    private readonly PlaywrightFixture _fixture = fixture;

    [Fact]
    public async Task Templates_AsAdmin_ListsTheSystemTemplates()
    {
        try
        {
            await AuthHelpers.ImpersonateAsAdminAsync(_fixture);

            using var request = new HttpRequestMessage(HttpMethod.Get, $"{_fixture.BaseUrl}/admin/notifications/templates");
            var response = await TestHttpClients.SendAsync(request);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Contains("Page changed", body);
            Assert.Contains("Mailing list confirmation", body);
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [Fact]
    public async Task Templates_AsEditor_Is404()
    {
        // Editors get the send capability and the two read-only notification surfaces by
        // default, but not the template CMS itself (DefaultAdminAccessSeeder).
        await AuthHelpers.ImpersonateAsEditorAsync(_fixture);

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_fixture.BaseUrl}/admin/notifications/templates");
        var response = await TestHttpClients.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task<string> FindMailingListConfirmationEditUrlAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_fixture.BaseUrl}/admin/notifications/templates");
        var response = await TestHttpClients.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();

        var marker = "Mailing list confirmation</a>";
        var titleIndex = body.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(titleIndex > 0, "Expected a 'Mailing list confirmation' row in the index.");
        var beforeTitle = body[..titleIndex];
        var hrefIndex = beforeTitle.LastIndexOf("href=\"", StringComparison.Ordinal);
        var start = hrefIndex + "href=\"".Length;
        var end = beforeTitle.IndexOf('"', start);
        return beforeTitle[start..end];
    }

    [Fact]
    public async Task AnUnknownPlaceholder_ShowsTheErrorSummary_AndTheDraftIsUnchanged()
    {
        try
        {
            await AuthHelpers.ImpersonateAsAdminAsync(_fixture);
            var cookie = TestHttpClients.ImpersonationCookieHeader;
            if (!string.IsNullOrEmpty(cookie))
            {
                var parts = cookie.Split('=', 2);
                await Page.Context.AddCookiesAsync([new Microsoft.Playwright.Cookie { Name = parts[0], Value = parts[1], Url = _fixture.BaseUrl }]);
            }

            var editPath = await FindMailingListConfirmationEditUrlAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}{editPath}");

            var bodyField = Page.Locator("#Body");
            var original = await bodyField.InputValueAsync();
            await bodyField.FillAsync(original + " {{NotAPlaceholder}}");
            // Scoped to the edit form: the admin nav tree's "Seed sample CMS pages" tile is also a
            // type=submit button and would otherwise satisfy an unscoped locator first.
            await Page.Locator("form[action$='/save'] button[type=submit]").First.ClickAsync();

            var summary = Page.Locator(".govuk-error-summary");
            await Expect(summary).ToBeVisibleAsync();
            Assert.Contains("{{NotAPlaceholder}}", await summary.InnerTextAsync());

            await Page.GotoAsync($"{_fixture.BaseUrl}{editPath}");
            var reloadedBody = await Page.Locator("#Body").InputValueAsync();
            Assert.DoesNotContain("NotAPlaceholder", reloadedBody);
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [Fact]
    public async Task SaveAndPreview_ShowsThePreviewPage()
    {
        try
        {
            await AuthHelpers.ImpersonateAsAdminAsync(_fixture);
            var cookie = TestHttpClients.ImpersonationCookieHeader;
            if (!string.IsNullOrEmpty(cookie))
            {
                var parts = cookie.Split('=', 2);
                await Page.Context.AddCookiesAsync([new Microsoft.Playwright.Cookie { Name = parts[0], Value = parts[1], Url = _fixture.BaseUrl }]);
            }

            var editPath = await FindMailingListConfirmationEditUrlAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}{editPath}");

            await Page.Locator("button[formaction$='/save-and-preview']").ClickAsync();

            await Page.WaitForURLAsync("**/versions/*/preview");
            var heading = Page.Locator("h1");
            await Expect(heading).ToContainTextAsync("Preview version");

            var iframeOrInset = Page.Locator("iframe.app-email-preview, .govuk-inset-text");
            Assert.True(await iframeOrInset.CountAsync() > 0);
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }
}
