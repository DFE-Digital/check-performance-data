using System.Text;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using DfE.CheckPerformanceData.E2ETests.Retrying;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;

namespace DfE.CheckPerformanceData.E2ETests.Journey;

// #969: the KS2 remove journey, "Child missing education" branch, driven in the browser.
// The Ground H and Ground I options carry the full regulation text as links to the
// School Attendance Regulations 2024, and the evidence explanation field is optional for
// this reason. The seeded KS2 window (Kingsmead, first included pupil Nina Smith) is the
// only journey that exercises Remove_KS2.json: every other remove journey test uses the
// seeded KS4 June window.
[Trait("Category", "FullRegression")]
[Collection("E2E")]
public sealed class Ks2ChildMissingEducationJourneyTests(PlaywrightFixture fixture) : SeedingPageTest(fixture)
{
    // The seeded KS2 window (DevDataSeeder.KeyStage2CheckingWindowId). Its September slot
    // holds a PupilData release the journey reads.
    private static readonly Guid Ks2WindowId = Guid.Parse("B4F61C83-2D7A-4E95-8C30-6A1E9F5B2D48");

    // The first included pupil at Kingsmead in the KS2 seed (Ks2SampleData, school 1).
    private const string PupilSurname = "Smith";
    private const string PupilFirstName = "Nina";

    // The journey appends the marker to the rendered label; the flow's title carries none
    // (FR-006).
    private const string ExplanationTitle =
        $"Explain how the evidence supports removing {PupilFirstName} {PupilSurname} (optional)";

    [RetryFact]
    public async Task Ks2Remove_ChildMissingEducation_GroundHintsAreLinksToTheRegulations()
    {
        await SeedHelpers.CleanupDevRequestsAsync(Fixture.SeedClient);

        await NavigateToCmePageAsync();

        // _Radio.cshtml renders each option id as {fieldName}-{value}.
        var groundHLink = Page.Locator("#q_why_removed-not-returned-after-agreed-leave-item-hint a");
        await Expect(groundHLink).ToHaveTextAsync("Ground H (regulation 9(1)(h) of the School Attendance Regulations 2024)");
        await Expect(groundHLink).ToHaveAttributeAsync("href", "https://www.legislation.gov.uk/uksi/2024/208/made");

        var groundILink = Page.Locator("#q_why_removed-no-agreed-leave-or-reason-item-hint a");
        await Expect(groundILink).ToHaveTextAsync("Ground I (regulation 9(1)(i) of the School Attendance Regulations 2024)");
        await Expect(groundILink).ToHaveAttributeAsync("href", "https://www.legislation.gov.uk/uksi/2024/208/made");

        // The "Other" option keeps no hint (FR-009).
        await Expect(Page.Locator("#q_why_removed-other-item-hint")).ToHaveCountAsync(0);
    }

    [RetryFact]
    public async Task Ks2Remove_ChildMissingEducation_ExplanationIsOptional_AndSubmitsEmpty()
    {
        await SeedHelpers.CleanupDevRequestsAsync(Fixture.SeedClient);

        await NavigateToCmePageAsync();
        await Page.Locator("input[name='q_why_removed'][value='not-returned-after-agreed-leave']").CheckAsync();
        await FillDateAsync("date-removed-from-roll", day: 1, month: 9, year: 2025);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Continue", Exact = true }).ClickAsync();
        await Page.WaitForURLAsync($"**/Journey/{Ks2WindowId}/page/evidence");

        // The journey appends the marker to the explanation label (FR-005, FR-006). The file
        // upload stays mandatory for this reason, so its label carries no marker (FR-007).
        await Expect(Page.GetByText(ExplanationTitle, new() { Exact = true })).ToBeVisibleAsync();
        await Expect(Page.GetByText("Upload files", new() { Exact = true })).ToBeVisibleAsync();

        await UploadAsync("evidence.pdf");

        // SC-002: continue with the explanation left empty, no validation error.
        Assert.Equal(string.Empty, await Page.Locator("#q_how_evidence_supports").InputValueAsync());
        await Page.GetByRole(AriaRole.Button, new() { Name = "Continue", Exact = true }).ClickAsync();
        await Page.WaitForURLAsync($"**/Journey/{Ks2WindowId}/summary");
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Summary of amendment request" }))
            .ToBeVisibleAsync();
        Assert.Equal(0, await Page.Locator(".govuk-error-summary").CountAsync());
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    // #380: #fileUpload is the enhanced control's button and the native input is hidden but
    // keeps its name. SetInputFilesAsync needs the input; it need not be visible.
    private async Task UploadAsync(string fileName)
    {
        await Page.Locator("input[name='fileUpload']").SetInputFilesAsync(new FilePayload
        {
            Name = fileName,
            MimeType = "application/pdf",
            Buffer = OnePagePdf()
        });
        await Page.GetByRole(AriaRole.Button, new() { Name = "Upload file", Exact = true }).ClickAsync();
        await Expect(Page.GetByRole(AriaRole.Link, new() { Name = fileName, Exact = true })).ToBeVisibleAsync();
    }

    // QuestionPartialModel renders date inputs as q_<id>_day/_month/_year, dashes in the
    // question id becoming underscores.
    private async Task FillDateAsync(string fieldName, int day, int month, int year)
    {
        var baseId = $"q_{fieldName.Replace("-", "_")}";
        await Page.Locator($"#{baseId}_day").FillAsync(day.ToString());
        await Page.Locator($"#{baseId}_month").FillAsync(month.ToString());
        await Page.Locator($"#{baseId}_year").FillAsync(year.ToString());
    }

    // The smallest valid one-page PDF, duplicated from EvidenceUploadFileLimitTests: this
    // project has no PDF library and takes no reference on the app.
    private static byte[] OnePagePdf()
    {
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>"
        ];

        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xrefOffset = pdf.Length;
        pdf.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");

        return Encoding.ASCII.GetBytes(pdf.ToString());
    }

    // The KS2 window has a single change type, so WhatToChange enters the journey directly.
    // Pupil search, reason, "Child missing education".
    private async Task NavigateToCmePageAsync()
    {
        await Page.GotoAsync($"{Fixture.BaseUrl}/WhatToChange/{Ks2WindowId}");
        await Page.WaitForURLAsync($"**/Journey/{Ks2WindowId}/**");

        var searchInput = Page.Locator("#pupil-search").First;
        await Expect(searchInput).ToBeVisibleAsync();
        await searchInput.FillAsync(PupilSurname);
        var pupil = Page.Locator("li[role='option']").GetByText($"{PupilSurname}, {PupilFirstName}");
        await Expect(pupil).ToBeVisibleAsync();
        await pupil.ClickAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Continue", Exact = true }).ClickAsync();
        await Page.WaitForURLAsync($"**/Journey/{Ks2WindowId}/page/reason");

        await Page.Locator("input[name='q_reason'][value='child-missing-education']").CheckAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Continue", Exact = true }).ClickAsync();
        await Page.WaitForURLAsync($"**/Journey/{Ks2WindowId}/page/child-missing-education");
    }
}
