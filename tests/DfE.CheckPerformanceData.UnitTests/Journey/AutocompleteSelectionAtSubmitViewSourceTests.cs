using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.Application.UnitTests.Journey;

public sealed class AutocompleteSelectionAtSubmitViewSourceTests
{
    [Fact]
    public void PupilSearch_starts_from_the_pupil_that_the_page_restores()
    {
        Assert.Contains(
            "var selectedPupil = { id: initialLabel ? @Json.Serialize(Model.SelectedPupilId ?? \"\") : '', label: initialLabel };",
            ViewSource("PupilSearch.cshtml"));
    }

    [Fact]
    public void PupilSearch_posts_the_id_only_when_the_box_shows_the_selected_row()
    {
        var view = ViewSource("PupilSearch.cshtml");

        Assert.Contains("return searchInput.value === selectedPupil.label ? selectedPupil.id : '';", view);
        Assert.Contains("searchInput.form.addEventListener('submit', function () {", view);
        Assert.Contains("document.getElementById('selectedPupilId').value = idOfTheRowInTheBox();", view);
    }

    [Fact]
    public void PupilSearch_writes_the_hidden_id_in_one_place()
    {
        var view = ViewSource("PupilSearch.cshtml");

        Assert.DoesNotContain("hiddenField", view);
        Assert.Single(Regex.Matches(view, @"getElementById\('selectedPupilId'\)"));
    }

    [Fact]
    public void Autocomplete_starts_from_the_answer_that_the_page_restores()
    {
        Assert.Contains(
            "var selectedOption = { label: initialLabel, code: initialLabel ? @Json.Serialize(Model.ExistingAnswer?.CodeValue ?? \"\") : '' };",
            ViewSource("_Autocomplete.cshtml"));
    }

    [Fact]
    public void Autocomplete_posts_the_answer_only_when_the_box_shows_the_selected_option()
    {
        var view = ViewSource("_Autocomplete.cshtml");

        Assert.Contains("input.form.addEventListener('submit', function () {", view);
        Assert.Contains("var boxShowsTheSelectedOption = input.value === selectedOption.label;", view);
        Assert.Contains("document.getElementById(fieldName + '-label-value').value = boxShowsTheSelectedOption ? selectedOption.label : '';", view);
        Assert.Contains("document.getElementById(fieldName + '-code-value').value = boxShowsTheSelectedOption ? selectedOption.code : '';", view);
    }

    [Fact]
    public void Autocomplete_writes_its_hidden_fields_in_one_place()
    {
        var view = ViewSource("_Autocomplete.cshtml");

        Assert.DoesNotContain("labelField", view);
        Assert.DoesNotContain("codeField", view);
    }

    private static string ViewSource(string viewName) =>
        File.ReadAllText(Path.Combine(
            RepoRoot, "src", "DfE.CheckPerformanceData.Web", "Views", "Journey", viewName));

    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFilePath())!, "..", "..", ".."));

    private static string ThisFilePath([CallerFilePath] string path = "") => path;
}
