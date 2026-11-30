using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using DfE.CheckPerformanceData.E2ETests.Retrying;
using Microsoft.Playwright;

namespace DfE.CheckPerformanceData.E2ETests.Journey;

[Trait("Category", "FullRegression")]
[Collection("E2E")]
public sealed class PupilSearchReplacedSelectionTests(PlaywrightFixture fixture) : SeedingPageTest(fixture)
{
    private static readonly Guid Ks4JuneWindowId = Guid.Parse("F34D285B-8660-4D12-9C30-787328DEAA0A");
    private static readonly Regex PupilSearchUrl = new("/pupil-search/");
    private static readonly Regex QuestionPageUrl = new($"/Journey/{Ks4JuneWindowId}/page/", RegexOptions.IgnoreCase);

    private const string SurnameOfSeveralIncludedPupils = "Smith";
    private const string TextThatMatchesNoPupil = "Zzzz";

    private ILocator SearchBox => Page.Locator("#pupil-search").First;

    [RetryFact]
    public async Task Text_typed_over_a_selected_pupil_with_no_row_selected_shows_the_error()
    {
        await StartRemoveJourneyAsync();
        var firstPupil = await SelectRowAsync(0);
        await ContinueToTheNextPageAsync();
        await GoBackToThePupilSearchAsync();
        Assert.Equal(firstPupil, await SearchBox.InputValueAsync());

        await TypeWithoutSelectingARowAsync(TextThatMatchesNoPupil);
        await ContinueAsync();

        await Expect(Page.Locator(".govuk-error-summary")).ToBeVisibleAsync();
        await Expect(Page).ToHaveURLAsync(PupilSearchUrl);
        Assert.Equal(firstPupil, await SearchBox.InputValueAsync());
    }

    [RetryFact]
    public async Task An_emptied_box_shows_the_error()
    {
        await StartRemoveJourneyAsync();
        await SelectRowAsync(0);
        await ContinueToTheNextPageAsync();
        await GoBackToThePupilSearchAsync();

        await TypeWithoutSelectingARowAsync(string.Empty);
        await ContinueAsync();

        await Expect(Page.Locator(".govuk-error-summary")).ToBeVisibleAsync();
        await Expect(Page).ToHaveURLAsync(PupilSearchUrl);
    }

    [RetryFact]
    public async Task An_unchanged_restored_pupil_continues()
    {
        await StartRemoveJourneyAsync();
        await SelectRowAsync(0);
        await ContinueToTheNextPageAsync();
        await GoBackToThePupilSearchAsync();

        await ContinueToTheNextPageAsync();
    }

    [RetryFact]
    public async Task Another_selected_row_replaces_the_restored_pupil()
    {
        await StartRemoveJourneyAsync();
        var firstPupil = await SelectRowAsync(0);
        await ContinueToTheNextPageAsync();
        await GoBackToThePupilSearchAsync();

        var secondPupil = await SelectRowAsync(1);
        Assert.NotEqual(firstPupil, secondPupil);
        await ContinueToTheNextPageAsync();
        await GoBackToThePupilSearchAsync();

        Assert.Equal(secondPupil, await SearchBox.InputValueAsync());
    }

    private async Task StartRemoveJourneyAsync()
    {
        await SeedHelpers.CleanupDevRequestsAsync(Fixture.SeedClient);
        await Page.GotoAsync($"{Fixture.BaseUrl}/WhatToChange/{Ks4JuneWindowId}");
        await Page.Locator("input[name='SelectedWhatToChange'][value='Remove']").CheckAsync();
        await ContinueAsync();
        await Page.WaitForURLAsync(PupilSearchUrl);
    }

    private async Task<string> SelectRowAsync(int index)
    {
        await Expect(SearchBox).ToBeVisibleAsync();
        await SearchBox.FillAsync(SurnameOfSeveralIncludedPupils);
        var row = Page.Locator("li[role='option']").Nth(index);
        await Expect(row).ToBeVisibleAsync();
        await row.ClickAsync();
        return await SearchBox.InputValueAsync();
    }

    private async Task TypeWithoutSelectingARowAsync(string text)
    {
        await SearchBox.FillAsync(text);
        await SearchBox.PressAsync("Escape");
    }

    private async Task ContinueToTheNextPageAsync()
    {
        await ContinueAsync();
        await Expect(Page).ToHaveURLAsync(QuestionPageUrl);
    }

    private async Task GoBackToThePupilSearchAsync()
    {
        await Page.Locator(".govuk-back-link").ClickAsync();
        await Page.WaitForURLAsync(PupilSearchUrl);
        await Expect(SearchBox).ToBeVisibleAsync();
    }

    private async Task ContinueAsync() =>
        await Page.GetByRole(AriaRole.Button, new() { Name = "Continue", Exact = true }).ClickAsync();
}
