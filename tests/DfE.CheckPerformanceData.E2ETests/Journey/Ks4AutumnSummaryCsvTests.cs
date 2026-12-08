using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;
using DfE.CheckPerformanceData.E2ETests.Retrying;

namespace DfE.CheckPerformanceData.E2ETests.Journey;

// The KS4 autumn Summary tab shows one school only the fields of its own summary CSV.
// The schema summary_schema.json declares the membership per field (x-summary-csv); the sign-in
// organisation type resolves to a summary CSV; the display service filters the tab and the CSV
// together. The shared fixture signs in as a type "1" school (Kingsmead), so the state class
// uses the fixture session and the independent class re-impersonates as the seeded
// independent school Abingdon (type "11") on its own Playwright context.
//
// The seed works out every summary value from the school's included pupils. Abingdon's row
// fills all 14 fields of the independent summary CSV. Kingsmead's row fills the state summary CSV, but
// the prior attainment and progress 8 fields are blank in 2025 and 2026, so the blank-value
// assertions read from the state tab.

[Trait("Category", "FullRegression")]
[Collection("E2E")]
public sealed class Ks4AutumnSummaryCsvIndependentTests(PlaywrightFixture fixture) : SeedingPageTest(fixture)
{
    // Seeded KS4 autumn window (DevDataSeeder.KeyStage4AutumnCheckingWindowId) whose summary
    // share holds one row per seeded school.
    private static readonly Guid SeededWindowId = Guid.Parse("7D2E9A14-5C38-4B6F-A0E1-3F8B6C2D4A97");

    // Abingdon's establishment number, as the supplier writes it. The state class pins
    // Kingsmead's number, so the two schools' files differ.
    private const string ExpectedLaestab = "9316095";

    // Drop the independent-school cookie onto this test's own context. SeedingPageTest has
    // already mirrored the fixture-wide editor cookie in, so this overwrites it by name.
    //
    // Must be `sealed override`, not `new`: xUnit dispatches IAsyncLifetime through the
    // interface map established at SeedingPageTest, so a hidden `new` method here is never
    // called and the tests would run as the fixture's state school.
    public sealed override async Task InitializeAsync()
    {
        await base.InitializeAsync();

        var header = await AuthHelpers.ImpersonateAsIndependentAsync(Fixture);
        Assert.NotNull(header);

        var equalsIndex = header.IndexOf('=');
        Assert.True(equalsIndex > 0, $"Malformed impersonation cookie header: '{header}'");

        await Context.AddCookiesAsync([new Cookie
        {
            Name = header[..equalsIndex],
            Value = header[(equalsIndex + 1)..],
            Url = Fixture.BaseUrl
        }]);
    }

    // FR-001: the independent school sees only its own summary CSV's fields.

    [RetryFact]
    public async Task SummaryTab_ShowsOnlyTheIndependentSummaryCsvFields()
    {
        var panel = await OpenSummaryPanelAsync();
        var labels = await FieldLabelsAsync(panel);

        // The lead-in field and fields of the independent summary CSV are present.
        Assert.Contains("DfE Establishment number", labels);
        Assert.Contains("Number of pupils at the end of Key Stage 4", labels);
        Assert.Contains("Average attainment 8 score per pupil", labels);
        Assert.Contains("Attainment 8 score for maths element", labels);
        Assert.Contains("% achieving grade 7 or above in English and maths", labels);

        // Fields outside the independent summary CSV are absent, though the seed holds values for
        // the state school: the first three are state only, the last two are state and
        // FE-college only.
        Assert.DoesNotContain("Number of key stage 4 pupils who are non-mobile", labels);
        Assert.DoesNotContain("% of key stage 4 pupils who are non-mobile", labels);
        Assert.DoesNotContain("Number of pupils with English as an additional language", labels);
        Assert.DoesNotContain("Number of pupils included in the Progress 8 score", labels);
        Assert.DoesNotContain("Low prior attainment band: number of pupils", labels);
    }

    // FR-005: a group heading shows only when the group keeps a visible field.

    [RetryFact]
    public async Task SummaryTab_HidesGroupHeadingsWithNoVisibleFields()
    {
        var panel = await OpenSummaryPanelAsync();
        var headings = await GroupHeadingsAsync(panel);

        // The cohort group keeps one field, so its heading stays.
        Assert.Contains("Cohort information for pupils at the end of key stage 4", headings);

        // Every field of these groups lies outside the independent summary CSV, so each heading
        // is gone with its fields.
        Assert.DoesNotContain("Progress 8 metadata", headings);
        Assert.DoesNotContain("Measures by pupil type - Low prior attainers", headings);
        Assert.DoesNotContain("Measures by pupil type - Middle prior attainers", headings);
        Assert.DoesNotContain("Measures by pupil type - High prior attainers", headings);
        Assert.DoesNotContain("Disadvantaged", headings);
    }

    // FR-007: the download holds one row for the school, one column per field of its own
    // summary CSV and no other column, and the header equals the tab's labels in order.

    [RetryFact]
    public async Task SummaryTab_CsvHoldsTheSchoolsRowWithItsOwnSummaryCsvColumns()
    {
        var panel = await OpenSummaryPanelAsync();
        var labels = await FieldLabelsAsync(panel);

        var download = await Page.RunAndWaitForDownloadAsync(() =>
            panel.GetByRole(AriaRole.Link, new() { Name = "summary", Exact = true }).ClickAsync());
        var lines = File.ReadAllLines(await download.PathAsync());

        // The header equals the tab's field labels, in the same order: one column per
        // field of this school's summary CSV and no other column.
        Assert.Equal(labels, lines[0].Split(','));

        // One row for the school, and the lead-in column carries its own establishment
        // number. The state class pins the other number, so the two files differ.
        Assert.Equal(2, lines.Length);
        Assert.Equal(ExpectedLaestab, lines[1].Split(',')[0]);
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    // Opens the window page, activates the Summary tab and returns its panel.
    private async Task<ILocator> OpenSummaryPanelAsync()
    {
        await Page.GotoAsync($"{Fixture.BaseUrl}/CheckYourPupilData/{SeededWindowId}");

        // The window page's tabs are the GOV.UK tabs component, so the tab is role "tab",
        // not a link. The panel takes the tab's name through its labelled-by, so it is
        // located by name the same way.
        var tab = Page.GetByRole(AriaRole.Tab, new() { Name = "Summary", Exact = true });
        await Expect(tab).ToBeVisibleAsync();
        await tab.ClickAsync();

        var panel = Page.GetByRole(AriaRole.Tabpanel, new() { Name = "Summary", Exact = true });
        await Expect(panel).ToBeVisibleAsync();
        return panel;
    }

    // The field labels the Summary panel shows, in display order.
    private static async Task<IReadOnlyList<string>> FieldLabelsAsync(ILocator panel)
    {
        var labels = await panel
            .Locator("dl.govuk-summary-list.cpd-summary-measures dt.govuk-summary-list__key")
            .AllTextContentsAsync();
        return labels.Select(label => label.Trim()).ToList();
    }

    // The group headings the Summary panel shows.
    private static async Task<IReadOnlyList<string>> GroupHeadingsAsync(ILocator panel)
    {
        var headings = await panel.Locator("h3.govuk-heading-m").AllTextContentsAsync();
        return headings.Select(heading => heading.Trim()).ToList();
    }
}

[Trait("Category", "FullRegression")]
[Collection("E2E")]
public sealed class Ks4AutumnSummaryCsvStateTests(PlaywrightFixture fixture) : SeedingPageTest(fixture)
{
    // Same seeded window as the independent class. No cookie override: the fixture session
    // is a type "1" school (Kingsmead), which resolves to the state summary CSV.
    private static readonly Guid SeededWindowId = Guid.Parse("7D2E9A14-5C38-4B6F-A0E1-3F8B6C2D4A97");

    // Kingsmead's establishment number, as the supplier writes it. The independent class
    // pins Abingdon's number, so the two schools' files differ.
    private const string ExpectedLaestab = "8604070";

    // FR-001: the state school sees every field of the state summary CSV.

    [RetryFact]
    public async Task SummaryTab_ShowsTheStateSummaryCsvFields()
    {
        var panel = await OpenSummaryPanelAsync();
        var labels = await FieldLabelsAsync(panel);
        var headings = await GroupHeadingsAsync(panel);

        // The lead-in field, state-only fields and a state-plus-FE-college field are present.
        Assert.Contains("DfE Establishment number", labels);
        Assert.Contains("Number of key stage 4 pupils who are non-mobile", labels);
        Assert.Contains("% of key stage 4 pupils who are non-mobile", labels);
        Assert.Contains("Number of pupils with English as an additional language", labels);
        Assert.Contains("Number of pupils included in the Progress 8 score", labels);
        Assert.Contains("Low prior attainment band: number of pupils", labels);

        // The Progress 8 metadata group's fields are blank but visible, so the heading stays.
        Assert.Contains("Progress 8 metadata", headings);
    }

    // FR-006: a field with no value for the school still shows, with its value blank.

    [RetryFact]
    public async Task SummaryTab_KeepsFieldsWithBlankValues()
    {
        var panel = await OpenSummaryPanelAsync();

        // The prior attainment and progress 8 fields are null in 2025 and 2026, so the seed
        // leaves them blank for the state school.
        Assert.Equal(string.Empty, await RowValueAsync(panel, "Low prior attainment band: number of pupils"));
        Assert.Equal(string.Empty, await RowValueAsync(panel, "Number of pupils included in the Progress 8 score"));
    }

    // FR-007: the download holds one row for the school, one column per field of its own
    // summary CSV and no other column, and the header equals the tab's labels in order.

    [RetryFact]
    public async Task SummaryTab_CsvHoldsTheSchoolsRowWithItsOwnSummaryCsvColumns()
    {
        var panel = await OpenSummaryPanelAsync();
        var labels = await FieldLabelsAsync(panel);

        var download = await Page.RunAndWaitForDownloadAsync(() =>
            panel.GetByRole(AriaRole.Link, new() { Name = "summary", Exact = true }).ClickAsync());
        var lines = File.ReadAllLines(await download.PathAsync());

        // The header equals the tab's field labels, in the same order: one column per
        // field of this school's summary CSV and no other column.
        Assert.Equal(labels, lines[0].Split(','));

        // One row for the school, and the lead-in column carries its own establishment
        // number. The independent class pins the other number, so the two files differ.
        Assert.Equal(2, lines.Length);
        Assert.Equal(ExpectedLaestab, lines[1].Split(',')[0]);
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    // Opens the window page, activates the Summary tab and returns its panel.
    private async Task<ILocator> OpenSummaryPanelAsync()
    {
        await Page.GotoAsync($"{Fixture.BaseUrl}/CheckYourPupilData/{SeededWindowId}");

        // The window page's tabs are the GOV.UK tabs component, so the tab is role "tab",
        // not a link. The panel takes the tab's name through its labelled-by, so it is
        // located by name the same way.
        var tab = Page.GetByRole(AriaRole.Tab, new() { Name = "Summary", Exact = true });
        await Expect(tab).ToBeVisibleAsync();
        await tab.ClickAsync();

        var panel = Page.GetByRole(AriaRole.Tabpanel, new() { Name = "Summary", Exact = true });
        await Expect(panel).ToBeVisibleAsync();
        return panel;
    }

    // The field labels the Summary panel shows, in display order.
    private static async Task<IReadOnlyList<string>> FieldLabelsAsync(ILocator panel)
    {
        var labels = await panel
            .Locator("dl.govuk-summary-list.cpd-summary-measures dt.govuk-summary-list__key")
            .AllTextContentsAsync();
        return labels.Select(label => label.Trim()).ToList();
    }

    // The group headings the Summary panel shows.
    private static async Task<IReadOnlyList<string>> GroupHeadingsAsync(ILocator panel)
    {
        var headings = await panel.Locator("h3.govuk-heading-m").AllTextContentsAsync();
        return headings.Select(heading => heading.Trim()).ToList();
    }

    // The value of the one field row with the given label, so a blank field can be asserted
    // as present-and-empty. The count check guards the case-insensitive substring match.
    private static async Task<string> RowValueAsync(ILocator panel, string label)
    {
        // Locate the row through its key. A Has: locator re-roots to the candidate row, so it
        // must not carry the panel's scope; a panel-scoped Has locator matches nothing.
        var key = panel.Locator("dt.govuk-summary-list__key", new() { HasText = label });
        Assert.Equal(1, await key.CountAsync());
        return (await key.Locator("xpath=..").Locator("dd.govuk-summary-list__value").InnerTextAsync()).Trim();
    }
}
