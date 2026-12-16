using System.Text;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;

namespace DfE.CheckPerformanceData.E2ETests.Journey;

[Trait("Category", "FullRegression")]
[Collection("E2E")]
public sealed class ImpersonationJourneyPreviewStorageTests(PlaywrightFixture fixture)
    : SeedingPageTest(fixture)
{
    private static readonly Guid WindowId = Guid.Parse("7D2E9A14-5C38-4B6F-A0E1-3F8B6C2D4A97");

    [SkippableFact]
    [Trait("Category", "Smoke")]
    public async Task Impersonated_journey_draft_upload_and_submit_leave_request_storage_unchanged()
    {
        var editorCookie = await AuthHelpers.ImpersonateAsEditorAsync(Fixture);
        await AttachCookieToContextAsync(editorCookie);

        await Page.GotoAsync($"{Fixture.BaseUrl}/dev/e2e/admin-session");
        await Page.WaitForURLAsync("**/admin/impersonation");
        await Page.Locator("#Laestab").FillAsync("8604070");
        await Page.Locator("#Urn").FillAsync("142313");
        await Page.Locator("#LowestAge").FillAsync("11");
        await Page.Locator("#HighestAge").FillAsync("16");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Continue to choose where to start" }).ClickAsync();
        await Page.WaitForURLAsync("**/admin/impersonation/choices");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Go to establishment home page" }).ClickAsync();

        var requestsBefore = await ChangeRequestProbeHelper.TryCountChangeRequestsAsync();
        Skip.If(requestsBefore is null, ChangeRequestProbeHelper.UnavailableReason);
        var blobsBefore = await EvidenceBlobProbeHelper.TryCountEvidenceAsync(WindowId);
        Skip.If(blobsBefore is null, "Cannot reach Azurite for the evidence blob probe.");
        var answerCanary = $"preview-canary-{Guid.NewGuid():N}";
        var canaryInSessionBefore = await ChangeRequestProbeHelper.TryContainsSessionValueAsync(answerCanary);
        Skip.If(canaryInSessionBefore is null, ChangeRequestProbeHelper.UnavailableReason);
        Assert.False(canaryInSessionBefore);

        await Page.GotoAsync($"{Fixture.BaseUrl}/WhatToChange/{WindowId}");
        await Page.GetByLabel("Remove").First.CheckAsync();
        await ContinueAsync();
        await Page.WaitForURLAsync($"**/Journey/{WindowId}/pupil-search/**");
        await Page.Locator("#pupil-search").FillAsync("Smith");
        await Page.Locator("li[role='option']").GetByText("Smith, Alice").ClickAsync();
        await ContinueAsync();
        await Page.WaitForURLAsync($"**/Journey/{WindowId}/page/reason");
        await Page.Locator("input[name='q_reason'][value='not-on-june-list']").CheckAsync();
        await ContinueAsync();
        await Page.WaitForURLAsync($"**/Journey/{WindowId}/page/evidence");

        await Page.Locator("input[name='fileUpload']").SetInputFilesAsync(new FilePayload
        {
            Name = "preview-evidence.pdf",
            MimeType = "application/pdf",
            Buffer = OnePagePdf()
        });
        await Page.Locator("#q_how_evidence_supports").FillAsync(answerCanary);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Upload file", Exact = true }).ClickAsync();
        await Expect(Page.GetByRole(AriaRole.Link, new() { Name = "preview-evidence.pdf", Exact = true }))
            .ToBeVisibleAsync();
        await ContinueAsync();
        await Page.WaitForURLAsync($"**/Journey/{WindowId}/summary");
        await Expect(Page.GetByText("preview changes", new() { Exact = false })).ToBeVisibleAsync();

        await Page.GetByRole(AriaRole.Button, new() { Name = "Save and continue later" }).ClickAsync();
        await Page.WaitForURLAsync($"**/Journey/{WindowId}/summary");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Submit request" }).ClickAsync();
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Preview only" })).ToBeVisibleAsync();
        await AxeChecks.ExpectNoViolationsAsync(Page, "Impersonation journey preview");

        await ChangeRequestProbeHelper.AssertNoRowsCreatedBetweenAsync(requestsBefore);
        Assert.Equal(blobsBefore, await EvidenceBlobProbeHelper.TryCountEvidenceAsync(WindowId));
        Assert.False(await ChangeRequestProbeHelper.TryContainsSessionValueAsync(answerCanary));
    }

    private async Task ContinueAsync() =>
        await Page.GetByRole(AriaRole.Button, new() { Name = "Continue", Exact = true }).ClickAsync();

    private async Task AttachCookieToContextAsync(string? cookieHeader)
    {
        if (string.IsNullOrEmpty(cookieHeader)) return;
        var equalsIndex = cookieHeader.IndexOf('=');
        if (equalsIndex <= 0) return;
        await Context.AddCookiesAsync([new Cookie
        {
            Name = cookieHeader[..equalsIndex],
            Value = cookieHeader[(equalsIndex + 1)..],
            Url = Fixture.BaseUrl
        }]);
    }

    // The smallest valid one-page PDF, duplicated from EvidenceUploadFileLimitTests: this
    // project has no PDF library and takes no reference on the app. The cross-reference table
    // matters: the app's parser (UglyToad.PdfPig) rejects a document without one.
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
}
