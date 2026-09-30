using System.Runtime.InteropServices;
using System.Text;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Newtonsoft.Json;

namespace DfE.CheckPerformanceData.E2ETests.Admin;

// Runs an axe-core scan over the admin surface ahead of an external accessibility audit.
// Five admin routes are checked against wcag2a/wcag2aa/wcag21a/wcag21aa: any violation
// fails the test with the rule id, its impact, how many nodes it hit, and the first couple
// of node selectors so a failure is actionable without re-running the scan by hand.
//
// Runs against a live container: Playwright drives a real Chromium browser through the
// deployment reachable at CPD_E2E_BASE_URL. Excluded from CI by the existing E2ETests
// filter — run it locally against a running deployment when accessibility work touches
// the admin area.
[Collection("E2E")]
public sealed class AdminAccessibilityTests(PlaywrightFixture fixture) : SeedingPageTest(fixture)
{
    public override BrowserNewContextOptions ContextOptions() =>
        new() { ViewportSize = new ViewportSize { Width = 1440, Height = 900 } };

    [SkippableTheory]
    [InlineData("/admin")]
    [InlineData("/admin/Search")]
    [InlineData("/admin/Search/Queries")]
    [InlineData("/admin/Search/ZeroResults")]
    [InlineData("/admin/messages")]
    [InlineData("/admin/notifications/templates")]
    [InlineData("/admin/notifications/stats")]
    public async Task AdminPage_HasNoWcagViolations(string path)
    {
        Skip.IfNot(RuntimeInformation.IsOSPlatform(OSPlatform.Linux),
            "Playwright browser test Linux-only");

        try
        {
            var adminCookie = await AuthHelpers.ImpersonateAsAdminAsync(Fixture);
            AttachCookieToContext(adminCookie);

            var response = await Page.GotoAsync($"{Fixture.BaseUrl}{path}");
            Assert.NotNull(response);
            Assert.Equal(200, response!.Status);

            await Page.Locator("#main-content").First.WaitForAsync(
                new LocatorWaitForOptions { State = WaitForSelectorState.Visible });

            var results = await Page.RunAxe(new AxeRunOptions
            {
                RunOnly = new RunOnlyOptions
                {
                    Type = "tag",
                    Values = new List<string> { "wcag2a", "wcag2aa", "wcag21a", "wcag21aa" },
                },
            });

            Assert.True(results.Violations.Length == 0, DescribeViolations(path, results.Violations));
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(Fixture);
        }
    }

    // The Schedule page's radios and start-date field only render for a version that is not
    // currently live, so scanning it needs a real draft rather than a fixed path. This creates a
    // throwaway draft on the seeded mailing-list confirmation template, scans its Schedule page,
    // then deletes the draft again so no other test is left with an extra version.
    [SkippableFact]
    public async Task SchedulePage_ForADraftVersion_HasNoWcagViolations()
    {
        Skip.IfNot(RuntimeInformation.IsOSPlatform(OSPlatform.Linux),
            "Playwright browser test Linux-only");

        string? templateId = null;
        try
        {
            var adminCookie = await AuthHelpers.ImpersonateAsAdminAsync(Fixture);
            AttachCookieToContext(adminCookie);

            templateId = await FindMailingListConfirmationTemplateIdAsync();
            await Page.GotoAsync($"{Fixture.BaseUrl}/admin/notifications/templates/{templateId}");
            var bodyField = Page.Locator("#Body");
            var original = await bodyField.InputValueAsync();
            await bodyField.FillAsync(original + $"\n\ne2e-{Guid.NewGuid():N}");
            await Page.Locator("form[action$='/save'] button[formaction$='/save-and-schedule']").ClickAsync();
            await Page.WaitForURLAsync("**/schedule");

            await Page.Locator("#main-content").First.WaitForAsync(
                new LocatorWaitForOptions { State = WaitForSelectorState.Visible });

            var results = await Page.RunAxe(new AxeRunOptions
            {
                RunOnly = new RunOnlyOptions
                {
                    Type = "tag",
                    Values = new List<string> { "wcag2a", "wcag2aa", "wcag21a", "wcag21aa" },
                },
            });

            Assert.True(
                results.Violations.Length == 0,
                DescribeViolations($"/admin/notifications/templates/{templateId}/versions/.../schedule", results.Violations));
        }
        finally
        {
            // In finally rather than only on the success path — a failed axe assertion above must
            // not leave a stray draft on the seeded template for the next test to trip over.
            if (templateId is not null)
            {
                await DeleteDraftVersionAsync(templateId);
            }
            await AuthHelpers.ImpersonateAsEditorAsync(Fixture);
        }
    }

    // The delete-confirmation page's refused-GET rendering (an inset only, no error summary) is
    // exercised here against the seeded live version, which every fresh stack has without needing
    // any state this test would have to clean up afterwards.
    [SkippableFact]
    public async Task ConfirmDeletePage_ForTheLiveVersion_HasNoWcagViolations()
    {
        Skip.IfNot(RuntimeInformation.IsOSPlatform(OSPlatform.Linux),
            "Playwright browser test Linux-only");

        try
        {
            var adminCookie = await AuthHelpers.ImpersonateAsAdminAsync(Fixture);
            AttachCookieToContext(adminCookie);

            var templateId = await FindMailingListConfirmationTemplateIdAsync();
            var path = $"/admin/notifications/templates/{templateId}/versions/1/delete";
            var response = await Page.GotoAsync($"{Fixture.BaseUrl}{path}");
            Assert.NotNull(response);
            Assert.Equal(200, response!.Status);

            await Page.Locator("#main-content").First.WaitForAsync(
                new LocatorWaitForOptions { State = WaitForSelectorState.Visible });

            var results = await Page.RunAxe(new AxeRunOptions
            {
                RunOnly = new RunOnlyOptions
                {
                    Type = "tag",
                    Values = new List<string> { "wcag2a", "wcag2aa", "wcag21a", "wcag21aa" },
                },
            });

            Assert.True(results.Violations.Length == 0, DescribeViolations(path, results.Violations));
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(Fixture);
        }
    }

    // The same pages in the states the clean scans above do not reach. A draft's Schedule page with
    // nothing chosen shows the field-level error markup; its delete confirmation is the deletable
    // state with the warning and the submit button; and a delete POST for the live version is
    // refused, which renders the error summary. Each scan runs on a throwaway draft that is removed
    // again in the finally block.
    [SkippableFact]
    public async Task SchedulePage_WithNothingChosen_HasNoWcagViolations()
    {
        Skip.IfNot(RuntimeInformation.IsOSPlatform(OSPlatform.Linux),
            "Playwright browser test Linux-only");

        string? templateId = null;
        try
        {
            var adminCookie = await AuthHelpers.ImpersonateAsAdminAsync(Fixture);
            AttachCookieToContext(adminCookie);

            templateId = await FindMailingListConfirmationTemplateIdAsync();
            await CreateDraftAndOpenItsSchedulePageAsync(templateId);

            await Page.Locator("form button[type=submit]:has-text('Save dates')").ClickAsync();
            await Page.Locator(".govuk-error-summary").WaitForAsync(
                new LocatorWaitForOptions { State = WaitForSelectorState.Visible });

            await AssertNoViolationsAsync("the schedule page with nothing chosen");
        }
        finally
        {
            if (templateId is not null)
            {
                await DeleteDraftVersionAsync(templateId);
            }
            await AuthHelpers.ImpersonateAsEditorAsync(Fixture);
        }
    }

    [SkippableFact]
    public async Task ConfirmDeletePage_ForADraftVersion_AndItsRefusedPost_HaveNoWcagViolations()
    {
        Skip.IfNot(RuntimeInformation.IsOSPlatform(OSPlatform.Linux),
            "Playwright browser test Linux-only");

        string? templateId = null;
        try
        {
            var adminCookie = await AuthHelpers.ImpersonateAsAdminAsync(Fixture);
            AttachCookieToContext(adminCookie);

            templateId = await FindMailingListConfirmationTemplateIdAsync();
            var draftVersion = await CreateDraftAndOpenItsSchedulePageAsync(templateId);

            await Page.GotoAsync(
                $"{Fixture.BaseUrl}/admin/notifications/templates/{templateId}/versions/{draftVersion}/delete");
            await Page.Locator("button:has-text('Yes, delete')").WaitForAsync(
                new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
            await AssertNoViolationsAsync("the delete confirmation for a draft version");

            // Re-aim the form at the live version so the POST is refused and the page comes back
            // with the error summary, which is the state worth scanning.
            await Page.Locator("form[action$='/delete']").EvaluateAsync(
                $"form => form.setAttribute('action', '/admin/notifications/templates/{templateId}/versions/1/delete')");
            await Page.Locator("button:has-text('Yes, delete')").ClickAsync();
            await Page.Locator(".govuk-error-summary").WaitForAsync(
                new LocatorWaitForOptions { State = WaitForSelectorState.Visible });

            await AssertNoViolationsAsync("the refused delete confirmation");
        }
        finally
        {
            if (templateId is not null)
            {
                await DeleteDraftVersionAsync(templateId);
            }
            await AuthHelpers.ImpersonateAsEditorAsync(Fixture);
        }
    }

    // Saves a throwaway draft on the template through the edit form's save-and-schedule button and
    // returns its version number, read from the schedule page URL it lands on.
    private async Task<string> CreateDraftAndOpenItsSchedulePageAsync(string templateId)
    {
        await Page.GotoAsync($"{Fixture.BaseUrl}/admin/notifications/templates/{templateId}");
        var bodyField = Page.Locator("#Body");
        var original = await bodyField.InputValueAsync();
        await bodyField.FillAsync(original + $"\n\ne2e-{Guid.NewGuid():N}");
        await Page.Locator("form[action$='/save'] button[formaction$='/save-and-schedule']").ClickAsync();
        await Page.WaitForURLAsync("**/schedule");
        await Page.Locator("#main-content").First.WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Visible });

        var segments = new Uri(Page.Url).AbsolutePath.TrimEnd('/').Split('/');
        return segments[^2];
    }

    private async Task AssertNoViolationsAsync(string description)
    {
        var results = await Page.RunAxe(new AxeRunOptions
        {
            RunOnly = new RunOnlyOptions
            {
                Type = "tag",
                Values = new List<string> { "wcag2a", "wcag2aa", "wcag21a", "wcag21aa" },
            },
        });

        Assert.True(results.Violations.Length == 0, DescribeViolations(description, results.Violations));
    }

    private async Task<string> FindMailingListConfirmationTemplateIdAsync()
    {
        var response = await Page.GotoAsync($"{Fixture.BaseUrl}/admin/notifications/templates");
        Assert.NotNull(response);
        var body = await response!.TextAsync();

        var marker = "Mailing list confirmation</a>";
        var titleIndex = body.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(titleIndex > 0, "Expected a 'Mailing list confirmation' row in the index.");
        var beforeTitle = body[..titleIndex];
        var hrefIndex = beforeTitle.LastIndexOf("href=\"", StringComparison.Ordinal);
        var start = hrefIndex + "href=\"".Length;
        var end = beforeTitle.IndexOf('"', start);
        return beforeTitle[start..end].TrimEnd('/').Split('/').Last();
    }

    private async Task DeleteDraftVersionAsync(string templateId)
    {
        await Page.GotoAsync($"{Fixture.BaseUrl}/admin/notifications/templates/{templateId}/versions");
        var draftRow = Page.Locator("tr", new PageLocatorOptions { HasTextString = "Draft" }).First;
        if (await draftRow.CountAsync() == 0) return;

        await draftRow.Locator("a:has-text('Delete')").ClickAsync();
        await Page.Locator("button:has-text('Yes, delete')").ClickAsync();
        await Page.WaitForURLAsync("**/versions");
    }

    private static string DescribeViolations(string path, AxeResultItem[] violations)
    {
        var sb = new StringBuilder();
        sb.Append(violations.Length).Append(" axe violation(s) on ").Append(path).Append(':').AppendLine();

        foreach (var violation in violations)
        {
            sb.Append("  - ").Append(violation.Id)
              .Append(" (impact: ").Append(violation.Impact ?? "unknown")
              .Append(", nodes: ").Append(violation.Nodes.Length).Append(')').AppendLine();

            foreach (var node in violation.Nodes.Take(2))
            {
                sb.Append("      target: ").Append(JsonConvert.SerializeObject(node.Target)).AppendLine();
            }
        }

        return sb.ToString();
    }

    private void AttachCookieToContext(string? cookieHeader)
    {
        if (string.IsNullOrEmpty(cookieHeader)) return;
        var equalsIndex = cookieHeader.IndexOf('=');
        if (equalsIndex <= 0) return;

        Context.AddCookiesAsync([new Cookie
        {
            Name = cookieHeader[..equalsIndex],
            Value = cookieHeader[(equalsIndex + 1)..],
            Url = Fixture.BaseUrl
        }]).GetAwaiter().GetResult();
    }
}
