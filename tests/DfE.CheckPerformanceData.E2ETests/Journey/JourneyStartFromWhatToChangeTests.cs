using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using DfE.CheckPerformanceData.E2ETests.Retrying;
using Microsoft.Playwright;

namespace DfE.CheckPerformanceData.E2ETests.Journey;

[Trait("Category", "FullRegression")]
[Collection("E2E")]
public sealed class JourneyStartFromWhatToChangeTests(PlaywrightFixture fixture) : SeedingPageTest(fixture)
{
    private static readonly Guid Ks4JuneWindowId = Guid.Parse("F34D285B-8660-4D12-9C30-787328DEAA0A");
    private static readonly Regex PupilSearchUrl = new("/pupil-search/");
    private static readonly Regex QuestionPageUrl = new($"/Journey/{Ks4JuneWindowId}/page/", RegexOptions.IgnoreCase);

    private const string Remove = "Remove";
    private const string Merge = "Merge";
    private const string SurnameOfSeveralIncludedPupils = "Smith";

    private ILocator SearchBox => Page.Locator("#pupil-search").First;
    private ILocator SelectedPupilId => Page.Locator("#selectedPupilId");

    [RetryFact]
    public async Task Another_change_type_after_an_unfinished_journey_opens_an_empty_pupil_search()
    {
        await SeedHelpers.CleanupDevRequestsAsync(Fixture.SeedClient);
        await StartJourneyAsync(Remove);
        await SelectTheFirstRowAsync();
        await ContinueToTheFirstQuestionAsync();

        await StartJourneyAsync(Merge);

        Assert.Equal(string.Empty, await SelectedPupilId.InputValueAsync());
        Assert.Equal(string.Empty, await SearchBox.InputValueAsync());
    }

    [RetryFact]
    public async Task The_same_change_type_started_again_opens_an_empty_pupil_search()
    {
        await SeedHelpers.CleanupDevRequestsAsync(Fixture.SeedClient);
        await StartJourneyAsync(Remove);
        await SelectTheFirstRowAsync();
        await ContinueToTheFirstQuestionAsync();

        await StartJourneyAsync(Remove);

        Assert.Equal(string.Empty, await SelectedPupilId.InputValueAsync());
        Assert.Equal(string.Empty, await SearchBox.InputValueAsync());
    }

    [RetryFact]
    public async Task Another_change_type_after_an_unfinished_journey_cannot_open_the_summary()
    {
        await SeedHelpers.CleanupDevRequestsAsync(Fixture.SeedClient);
        await StartJourneyAsync(Remove);
        await SelectTheFirstRowAsync();
        await ContinueToTheFirstQuestionAsync();
        await AnswerTheFirstQuestionAsync();

        await StartJourneyAsync(Merge);
        await Page.GotoAsync($"{Fixture.BaseUrl}/Journey/{Ks4JuneWindowId}/summary");

        await Expect(Page).ToHaveURLAsync(PupilSearchUrl);
    }

    [RetryFact]
    public async Task A_journey_that_starts_after_check_your_pupil_data_opens_an_empty_pupil_search()
    {
        await SeedHelpers.CleanupDevRequestsAsync(Fixture.SeedClient);
        await StartJourneyAsync(Remove);
        await SelectTheFirstRowAsync();
        await ContinueToTheFirstQuestionAsync();

        await Page.GotoAsync($"{Fixture.BaseUrl}/CheckYourPupilData/{Ks4JuneWindowId}");
        await StartJourneyAsync(Remove);

        Assert.Equal(string.Empty, await SelectedPupilId.InputValueAsync());
        Assert.Equal(string.Empty, await SearchBox.InputValueAsync());
    }

    private async Task StartJourneyAsync(string change)
    {
        await Page.GotoAsync($"{Fixture.BaseUrl}/WhatToChange/{Ks4JuneWindowId}");
        await Page.Locator($"input[name='SelectedWhatToChange'][value='{change}']").CheckAsync();
        await ContinueAsync();
        await Page.WaitForURLAsync(PupilSearchUrl);
        await Expect(SearchBox).ToBeVisibleAsync();
    }

    private async Task SelectTheFirstRowAsync()
    {
        await SearchBox.FillAsync(SurnameOfSeveralIncludedPupils);
        var row = Page.Locator("li[role='option']").First;
        await Expect(row).ToBeVisibleAsync();
        await row.ClickAsync();
    }

    private async Task ContinueToTheFirstQuestionAsync()
    {
        await ContinueAsync();
        await Expect(Page).ToHaveURLAsync(QuestionPageUrl);
    }

    private async Task AnswerTheFirstQuestionAsync()
    {
        var questionPage = Page.Url;
        await Page.Locator("main input[type='radio']").First.CheckAsync();
        await ContinueAsync();
        await Expect(Page).Not.ToHaveURLAsync(questionPage);
    }

    private async Task ContinueAsync() =>
        await Page.GetByRole(AriaRole.Button, new() { Name = "Continue", Exact = true }).ClickAsync();
}
