using System.Runtime.InteropServices;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;

namespace DfE.CheckPerformanceData.E2ETests.Admin;

// #319: an admin can build a window that runs two checking exercises on different date ranges,
// which previously had to be done by hand in the database.
//
// The acceptance criteria this walks:
//   * two or more exercises, each on its own dates;
//   * the outer pair is derived, not typed — the wizard has no window-level date step at all, and
//     the summary shows the union;
//   * a single-exercise window is no harder than before (one date page instead of the two the old
//     window-level start/end steps took).
[Trait("Category", "FullRegression")]
[Collection("E2E")]
public sealed class WindowExerciseWizardTests(PlaywrightFixture fixture) : SeedingPageTest(fixture)
{
    public override BrowserNewContextOptions ContextOptions() =>
        new() { ViewportSize = new ViewportSize { Width = 1440, Height = 900 } };

    [SkippableFact]
    public async Task An_admin_can_create_a_window_that_runs_two_exercises_on_different_dates()
    {
        Skip.IfNot(RuntimeInformation.IsOSPlatform(OSPlatform.Linux),
            "Playwright browser test Linux-only");

        try
        {
            AttachCookieToContext(await AuthHelpers.ImpersonateAsAdminAsync(Fixture));

            string title = $"E2E 16 to 19 {Guid.NewGuid():N}"[..24];

            await StartWizardAsync(title, windowType: "Post16");

            // Post16 takes both exercises by default; there is no exercise step to pass through.
            // Pupil data checking runs for a fortnight...
            DateTime start = DateTime.UtcNow.AddMonths(2).Date;
            await Expect(Page.Locator("h1")).ToContainTextAsync("Pupil data checking dates");
            await FillDatesAsync(start, start.AddDays(14));

            // ...and results enquiry carries on for months after it, inside the same window.
            DateTime enquiryEnd = start.AddMonths(5);
            await Expect(Page.Locator("h1")).ToContainTextAsync("Results enquiry dates");
            await FillDatesAsync(start, enquiryEnd);

            // Check answers, then create.
            await Expect(Page.Locator("h1")).ToContainTextAsync("Check your answers");
            string checkAnswers = await Page.Locator("body").InnerTextAsync();
            Assert.Contains("Pupil data checking dates", checkAnswers);
            Assert.Contains("Results enquiry dates", checkAnswers);
            await Page.ClickAsync("main.admin-main button[type='submit']");

            // The summary derives the window's own dates as the union of the two exercises.
            await Expect(Page.Locator("h1")).ToContainTextAsync(title);
            string summary = await Page.Locator("body").InnerTextAsync();

            Assert.Contains("(earliest exercise start)", summary);
            Assert.Contains("(latest exercise end)", summary);
            Assert.Contains(enquiryEnd.ToString("dd/MM/yyyy"), summary);

            // Each exercise validates on its own, so each gets its own summary card and its own
            // state. The card title carries the kind label, whatever name the exercise has.
            Assert.Contains("Validated", summary);
            var cardTitles = Page.Locator(".govuk-summary-card__title");
            await Expect(cardTitles.Filter(new() { HasText = "Pupil data checking" })).ToHaveCountAsync(1);
            await Expect(cardTitles.Filter(new() { HasText = "Results enquiry" })).ToHaveCountAsync(1);
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(Fixture);
        }
    }

    [SkippableFact]
    [Trait("Category", "Smoke")]
    public async Task A_single_exercise_window_asks_for_one_set_of_dates()
    {
        Skip.IfNot(RuntimeInformation.IsOSPlatform(OSPlatform.Linux),
            "Playwright browser test Linux-only");

        try
        {
            AttachCookieToContext(await AuthHelpers.ImpersonateAsAdminAsync(Fixture));

            string title = $"E2E KS4 {Guid.NewGuid():N}"[..20];

            await StartWizardAsync(title, windowType: "KS4June");

            // KS4 June takes pupil data checking only, and goes straight to its dates.
            DateTime start = DateTime.UtcNow.AddMonths(2).Date;
            await Expect(Page.Locator("h1")).ToContainTextAsync("Pupil data checking dates");
            await FillDatesAsync(start, start.AddDays(14));

            // Straight to check answers — one exercise means one date page, not two.
            await Expect(Page.Locator("h1")).ToContainTextAsync("Check your answers");
            await Page.ClickAsync("main.admin-main button[type='submit']");

            await Expect(Page.Locator("h1")).ToContainTextAsync(title);
            string summary = await Page.Locator("body").InnerTextAsync();
            Assert.Contains("Pupil data checking", summary);
            Assert.DoesNotContain("Results enquiry", summary);
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(Fixture);
        }
    }

    // Copied from the sibling admin tests: the impersonation cookie has to be pushed onto the
    // Playwright context, because the helper authenticates over HttpClient.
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

    // Title, then window type. There is no exercise step: the window takes its type's default
    // exercises. There is no key stage step: it is derived from the type.
    private async Task StartWizardAsync(string title, string windowType)
    {
        await Page.GotoAsync($"{Fixture.BaseUrl}/admin/windows/new");
        await Page.FillAsync("input[name='Title']", title);
        await Page.ClickAsync("main.admin-main button[type='submit']");

        await Page.CheckAsync($"input[name='WindowType'][value='{windowType}']");
        await Page.ClickAsync("main.admin-main button[type='submit']");
    }

    // Both ends of one exercise's range live on a single page.
    private async Task FillDatesAsync(DateTime start, DateTime end)
    {
        await Page.FillAsync("input[name='StartDate.Day']", start.Day.ToString());
        await Page.FillAsync("input[name='StartDate.Month']", start.Month.ToString());
        await Page.FillAsync("input[name='StartDate.Year']", start.Year.ToString());
        await Page.FillAsync("input[name='EndDate.Day']", end.Day.ToString());
        await Page.FillAsync("input[name='EndDate.Month']", end.Month.ToString());
        await Page.FillAsync("input[name='EndDate.Year']", end.Year.ToString());
        await Page.ClickAsync("main.admin-main button[type='submit']");
    }
}
