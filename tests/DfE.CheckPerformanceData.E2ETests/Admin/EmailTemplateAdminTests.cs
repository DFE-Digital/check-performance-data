using System.Net;
using System.Text.RegularExpressions;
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
            var response = await _fixture.SeedClient.SendAsync(request);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Contains("Page changed", body);
            Assert.Contains("Mailing list confirmation", body);
            Assert.Contains("Page follow confirmation", body);
            Assert.Contains("Page follow welcome", body);
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [Fact]
    public async Task Templates_AsAdmin_EverySystemTemplateIsLive()
    {
        // A fresh stack seeds each required template published as version 1 — this is what
        // "works out of the box" means in practice.
        try
        {
            await AuthHelpers.ImpersonateAsAdminAsync(_fixture);

            using var request = new HttpRequestMessage(HttpMethod.Get, $"{_fixture.BaseUrl}/admin/notifications/templates");
            var response = await _fixture.SeedClient.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();

            var liveTagCount = System.Text.RegularExpressions.Regex.Matches(
                body, "govuk-tag--green\">In use").Count;
            Assert.True(liveTagCount >= 3, $"Expected at least 3 'In use' tags, found {liveTagCount}.");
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
        var response = await _fixture.SeedClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task<string> FindMailingListConfirmationEditUrlAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_fixture.BaseUrl}/admin/notifications/templates");
        var response = await _fixture.SeedClient.SendAsync(request);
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
            var cookie = _fixture.SeedClient.ImpersonationCookieHeader;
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

    // Single curly brackets and a placeholder with no name are refused on save, each with its own
    // message, and the draft keeps its old text.
    [Fact]
    public async Task StrayCurlyBrackets_AndAPlaceholderWithNoName_AreRefusedOnSave()
    {
        try
        {
            await LogInAsAdminInBrowserAsync();
            var editPath = await FindMailingListConfirmationEditUrlAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}{editPath}");

            var bodyField = Page.Locator("#Body");
            var original = await bodyField.InputValueAsync();
            await bodyField.FillAsync(original + "\n\nHello {ListName} and {{}}");
            await Page.Locator("form[action$='/save'] button[type=submit]").First.ClickAsync();

            var summary = Page.Locator(".govuk-error-summary");
            await Expect(summary).ToContainTextAsync("Use exactly two curly brackets on each side of a placeholder");
            await Expect(summary).ToContainTextAsync("A placeholder needs a name between the curly brackets");
            await Expect(summary.Locator("a").First).ToHaveAttributeAsync("href", "#Body");

            await Page.GotoAsync($"{_fixture.BaseUrl}{editPath}");
            Assert.Equal(original, await Page.Locator("#Body").InputValueAsync());
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    // The sign-up confirmation email never gets the name typed on the form, so its name
    // placeholders are described as always blank.
    [Fact]
    public async Task TheSignUpConfirmationPlaceholderHelp_SaysTheNamesAreAlwaysBlank()
    {
        try
        {
            await LogInAsAdminInBrowserAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}{await FindMailingListConfirmationEditUrlAsync()}");

            await Page.Locator(".govuk-details__summary", new() { HasText = "Placeholders you can use in this email" }).ClickAsync();

            foreach (var name in new[] { "FirstName", "LastName" })
            {
                var row = Page.Locator("tr", new() { Has = Page.Locator("code", new() { HasTextString = $"{{{{{name}}}}}" }) });
                await Expect(row).ToHaveCountAsync(1);
                await Expect(row).ToContainTextAsync("Always blank at the moment");
                await Expect(row).ToContainTextAsync($"{{{{{name}|there}}}}");
            }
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
            var cookie = _fixture.SeedClient.ImpersonationCookieHeader;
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

    private async Task LogInAsAdminInBrowserAsync()
    {
        await AuthHelpers.ImpersonateAsAdminAsync(_fixture);
        var cookie = _fixture.SeedClient.ImpersonationCookieHeader;
        if (!string.IsNullOrEmpty(cookie))
        {
            var parts = cookie.Split('=', 2);
            await Page.Context.AddCookiesAsync([new Microsoft.Playwright.Cookie { Name = parts[0], Value = parts[1], Url = _fixture.BaseUrl }]);
        }
    }

    [Fact]
    public async Task TheLiveVersionOffersNoDeleteLink()
    {
        try
        {
            await LogInAsAdminInBrowserAsync();
            var editPath = await FindMailingListConfirmationEditUrlAsync();
            var templateId = editPath.TrimEnd('/').Split('/').Last();

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/templates/{templateId}/versions");
            var deleteLinks = Page.Locator("a:has-text('Delete')");
            var count = await deleteLinks.CountAsync();
            for (var i = 0; i < count; i++)
            {
                var href = await deleteLinks.Nth(i).GetAttributeAsync("href");
                Assert.False(href is not null && href.EndsWith("/versions/1/delete"), "The live version must not offer a Delete link.");
            }

            // A direct GET still shows the reason, with no button, rather than 404 or a crash.
            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/templates/{templateId}/versions/1/delete");
            await Expect(Page.Locator("h1")).ToContainTextAsync("Delete version 1");
            Assert.Equal(0, await Page.Locator("button:has-text('Yes, delete')").CountAsync());
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [Fact]
    public async Task SchedulingADraftForLater_ShowsItAsScheduled_AndThenItCanBeCancelledAndDeleted()
    {
        try
        {
            await LogInAsAdminInBrowserAsync();
            var editPath = await FindMailingListConfirmationEditUrlAsync();
            var templateId = editPath.TrimEnd('/').Split('/').Last();

            // Edit and save a throwaway draft.
            await Page.GotoAsync($"{_fixture.BaseUrl}{editPath}");
            var bodyField = Page.Locator("#Body");
            var original = await bodyField.InputValueAsync();
            var marker = $"e2e-{Guid.NewGuid():N}"[..12];
            await bodyField.FillAsync(original + $"\n\n{marker}");
            await Page.Locator("form[action$='/save'] button[formaction$='/save-and-schedule']").ClickAsync();

            await Page.WaitForURLAsync("**/schedule");

            var future = DateTime.UtcNow.AddDays(30);
            var londonZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");
            var ukTime = TimeZoneInfo.ConvertTimeFromUtc(future, londonZone);
            var typed = ukTime.ToString("yyyy-MM-ddTHH:mm");

            await Page.Locator("#StartOption-2").CheckAsync();
            await Page.Locator("#StartAt").FillAsync(typed);
            await Page.Locator("button:has-text('Save dates')").ClickAsync();

            await Page.WaitForURLAsync("**/versions");
            await Expect(Page.Locator("body")).ToContainTextAsync("Scheduled");

            // Open Change dates for the new version and cancel the schedule.
            var scheduledRow = Page.Locator("tr", new PageLocatorOptions { HasTextString = "Scheduled" }).First;
            await scheduledRow.Locator("a:has-text('Change dates')").ClickAsync();
            await Page.Locator("button:has-text('Cancel the schedule')").ClickAsync();

            await Page.WaitForURLAsync("**/versions");
            await Expect(Page.Locator("body")).ToContainTextAsync("cancelled");

            // Delete that throwaway version, leaving the template exactly as it was.
            var deleteRow = Page.Locator("tr", new PageLocatorOptions { HasTextString = "Draft" }).First;
            await deleteRow.Locator("a:has-text('Delete')").ClickAsync();
            await Page.Locator("button:has-text('Yes, delete')").ClickAsync();

            await Page.WaitForURLAsync("**/versions");
            await Expect(Page.Locator("body")).ToContainTextAsync("deleted version");
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [Fact]
    public async Task DeletingWithJavaScriptOff_Works()
    {
        // The delete confirmation is a plain form, not a JavaScript dialogue — this proves it works
        // with none of the client-side enhancement any of the other admin pages rely on.
        try
        {
            await AuthHelpers.ImpersonateAsAdminAsync(_fixture);
            var editPath = await FindMailingListConfirmationEditUrlAsync();
            var templateId = editPath.TrimEnd('/').Split('/').Last();

            await using var context = await Browser.NewContextAsync(new BrowserNewContextOptions
            {
                JavaScriptEnabled = false,
            });
            var impersonation = _fixture.SeedClient.ImpersonationCookieHeader;
            if (!string.IsNullOrEmpty(impersonation))
            {
                var equalsIndex = impersonation.IndexOf('=');
                await context.AddCookiesAsync([new Microsoft.Playwright.Cookie
                {
                    Name = impersonation[..equalsIndex],
                    Value = impersonation[(equalsIndex + 1)..],
                    Url = _fixture.BaseUrl,
                }]);
            }

            var page = await context.NewPageAsync();

            // A throwaway draft, created with a plain form submit rather than any JS-driven button.
            await page.GotoAsync($"{_fixture.BaseUrl}{editPath}");
            var bodyField = page.Locator("#Body");
            var original = await bodyField.InputValueAsync();
            var marker = $"e2e-nojs-{Guid.NewGuid():N}"[..16];
            await bodyField.FillAsync(original + $"\n\n{marker}");
            await page.Locator("form[action$='/save'] button[type=submit]").First.ClickAsync();

            await page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/templates/{templateId}/versions");
            var draftRow = page.Locator("tr", new PageLocatorOptions { HasTextString = "Draft" }).First;
            await draftRow.Locator("a:has-text('Delete')").ClickAsync();

            await Expect(page.Locator("h1")).ToContainTextAsync("Delete version");
            await page.Locator("button:has-text('Yes, delete')").ClickAsync();

            await page.WaitForURLAsync("**/versions");
            // The exact success banner, not a substring of the page: the versions page also says
            // "N deleted versions not shown" once any version has ever been deleted. Scoped to the
            // success banner because the layout also shows an "Emails are not being sent" banner
            // whenever sending is not live (for example when no Notify API key is configured).
            await Expect(page.Locator(
                    ".govuk-notification-banner--success .govuk-notification-banner__heading"))
                .ToHaveTextAsync(new Regex(@"^\s*Version \d+ deleted\.\s*$"));
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }
}
