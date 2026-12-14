using System.Text.Json;
using DfE.CheckPerformanceData.Application.CheckYourPupilData;

namespace DfE.CheckPerformanceData.UnitTests.CheckYourPupilData;

public class ExerciseDisplayServiceTests
{
    private static ExerciseDisplayService Service() => new();

    [Fact]
    public void Uses_each_uploaded_schema_for_table_search_and_download()
    {
        var included = Definition("students-included", true, "Last name", false);
        var nonIncluded = Definition("students-non-included", false, "Family name", true);
        var rows = new List<Dictionary<string, string>>
        {
            new() { ["INCLUDED"] = "True", ["SURNAME"] = "Watkins", ["LAESTAB"] = "1234567" },
            new() { ["INCLUDED"] = "False", ["SURNAME"] = "Konsa", ["LAESTAB"] = "7654321" }
        };

        var view = Service().BuildTable(rows, [included, nonIncluded],
            "students-non-included", "kon", 0, 10);

        Assert.Equal(["Family name", "DfE number"], view.Selected.Columns.Select(c => c.Label));
        Assert.Single(view.Rows);
        Assert.Equal("Konsa", view.Rows[0]["SURNAME"]);
        var csv = System.Text.Encoding.UTF8.GetString(Service().Csv(view.Selected));
        Assert.StartsWith("Surname,DfE number", csv);
        Assert.Contains("Konsa,7654321", csv);
        Assert.DoesNotContain(included.Columns, c => c.Field == "LAESTAB");
    }

    [Theory]
    [InlineData("John Smith", "John")]
    [InlineData("Smith John", "John")]
    [InlineData("Smith, Jo", "John")]
    [InlineData("Jane", "Jane")]
    public void A_search_matches_every_word_against_the_searchable_columns(string search, string expectedForename)
    {
        using var json = JsonDocument.Parse("""
            {
              "x-ingress": { "collection": "pupils" },
              "properties": {
                "SURNAME": { "x-display": { "label": "Last name", "visible": true, "order": 0, "searchable": true },
                             "x-csv": { "columns": { "default": "A" }, "heading": "Surname" } },
                "FORENAME": { "x-display": { "label": "First name", "visible": true, "order": 1, "searchable": true },
                              "x-csv": { "columns": { "default": "B" }, "heading": "Forename" } },
                "LAESTAB": { "x-display": { "label": "DfE number", "visible": true, "order": 2 },
                             "x-csv": { "columns": { "default": "C" }, "heading": "DfE number" } }
              }
            }
            """);
        var definition = Service().ParseDefinition("pupils", null, json.RootElement);
        var rows = new List<Dictionary<string, string>>
        {
            new() { ["SURNAME"] = "Smith", ["FORENAME"] = "John", ["LAESTAB"] = "1234567" },
            new() { ["SURNAME"] = "Smith", ["FORENAME"] = "Jane", ["LAESTAB"] = "1234567" },
            new() { ["SURNAME"] = "Jones", ["FORENAME"] = "John", ["LAESTAB"] = "1234567" }
        };

        var view = Service().BuildTable(rows, [definition], null, search, 0, 10);

        var row = Assert.Single(view.Rows);
        Assert.Equal(expectedForename, row["FORENAME"]);
        Assert.Equal("Smith", row["SURNAME"]);
    }

    [Theory]
    [InlineData("A860", true)]      // the start of the UPN
    [InlineData("8604", false)]     // inside the UPN: was a substring match, now start of word only
    [InlineData("Smi", true)]
    [InlineData("mith", false)]
    public void A_search_matches_an_identifier_column_from_its_start_only(string search, bool expected)
    {
        // Searchable columns are schema-driven and can hold identifiers. The tabs use the same
        // start-of-word rule for every column as the journey autocomplete (PupilSearchTerms).
        using var json = JsonDocument.Parse("""
            {
              "x-ingress": { "collection": "pupils" },
              "properties": {
                "SURNAME": { "x-display": { "label": "Last name", "visible": true, "order": 0, "searchable": true },
                             "x-csv": { "columns": { "default": "A" }, "heading": "Surname" } },
                "UPN": { "x-display": { "label": "UPN", "visible": true, "order": 1, "searchable": true },
                         "x-csv": { "columns": { "default": "B" }, "heading": "UPN" } }
              }
            }
            """);
        var definition = Service().ParseDefinition("pupils", null, json.RootElement);
        var rows = new List<Dictionary<string, string>>
        {
            new() { ["SURNAME"] = "Smith", ["UPN"] = "A8604070001B" }
        };

        var view = Service().BuildTable(rows, [definition], null, search, 0, 10);

        Assert.Equal(expected ? 1 : 0, view.Rows.Count);
    }

    [Fact]
    public void A_search_does_not_reach_a_column_the_schema_does_not_mark_searchable()
    {
        var definition = Definition("pupils", true, "Last name", true);
        var rows = new List<Dictionary<string, string>>
        {
            new() { ["INCLUDED"] = "True", ["SURNAME"] = "Smith", ["LAESTAB"] = "1234567" }
        };

        Assert.Empty(Service().BuildTable(rows, [definition], null, "Smith 1234567", 0, 10).Rows);
    }

    [Fact]
    public void Replacing_an_uploaded_schema_changes_the_display_definition()
    {
        var oldDefinition = Definition("students-non-included", false, "Last name", false);
        var newDefinition = Definition("students-non-included", false, "Family name", true);

        Assert.Equal("Last name", oldDefinition.Columns[0].Label);
        Assert.Equal(["Family name", "DfE number"], newDefinition.Columns.Select(c => c.Label));
    }

    [Fact]
    public void Reads_combined_envelope_without_losing_dataset_provenance()
    {
        using var json = JsonDocument.Parse("""
            {"students-included":[{"SURNAME":"Watkins"}],"students-non-included":[{"SURNAME":"Konsa"}],"results-included":[{"SURNAME":"Watkins","GNUMBER":"123"}]}
            """);
        var rows = Service().ReadRows(json.RootElement);
        var definitions = new[]
        {
            Definition("students-included", true, "Last name", false),
            Definition("students-non-included", false, "Last name", false)
        };

        Assert.Single(Service().BuildTable(rows, definitions, "students-included", null, 0, 10).Rows);
        Assert.Single(Service().BuildTable(rows, definitions, "students-non-included", null, 0, 10).Rows);
    }

    [Fact]
    public void Uses_ingress_inclusion_marker_when_all_schema_fields_are_present()
    {
        var rows = new List<Dictionary<string, string>>
        {
            new() { ["INCLUDED"] = "True", ["SURNAME"] = "Watkins", ["LAESTAB"] = "123" },
            new() { ["INCLUDED"] = "False", ["SURNAME"] = "Konsa", ["LAESTAB"] = "123" }
        };
        var definitions = new[]
        {
            Definition("students-included", true, "Last name", false),
            Definition("students-non-included", false, "Last name", false)
        };

        Assert.Single(Service().BuildTable(rows, definitions, "students-included", null, 0, 10).Rows);
        Assert.Single(Service().BuildTable(rows, definitions, "students-non-included", null, 0, 10).Rows);
    }

    [Fact]
    public void Slots_that_share_a_schema_present_as_one_dataset()
    {
        // A results enquiry has one slot per supplier file (main, late, revised...) but every file
        // has the same shape and lands in the same per-school blob, so the page shows one dataset.
        var main = Definition("results-included", true, "Last name", false);
        var late = Definition("results-included", true, "Last name", false);
        var rows = new List<Dictionary<string, string>>
        {
            new() { ["SURNAME"] = "Watkins", ["SOURCE"] = "16to19_MAIN" },
            new() { ["SURNAME"] = "Konsa", ["SOURCE"] = "16to19_LR1" }
        };

        var view = Service().BuildTable(rows, [main, late], null, null, 0, 10);

        var only = Assert.Single(view.Datasets);
        Assert.Equal("results-included", only.Key);
        Assert.Equal(2, view.Rows.Count);
    }

    [Fact]
    public void A_table_sorts_its_rows_by_the_visible_columns_in_display_order()
    {
        // Last name first (order 0), then the DfE number (order 1). Nothing in the code names a
        // field: the schema's visible columns decide.
        var definition = Definition("pupils", true, "Last name", true);
        var rows = new List<Dictionary<string, string>>
        {
            new() { ["SURNAME"] = "smith", ["LAESTAB"] = "2" },
            new() { ["SURNAME"] = "Adams", ["LAESTAB"] = "9" },
            new() { ["SURNAME"] = "Smith", ["LAESTAB"] = "1" }
        };

        var view = Service().BuildTable(rows, [definition], null, null, 0, 10);

        Assert.Equal(["Adams 9", "Smith 1", "smith 2"], view.Rows.Select(r => $"{r["SURNAME"]} {r["LAESTAB"]}"));
    }

    [Fact]
    public void A_row_is_placed_by_its_fields_not_by_a_named_column()
    {
        // The 16-19 previously published file names its columns with a _0 suffix. Its rows reach
        // their dataset because they fill that schema's fields, not because the code knows the name.
        var included = Definition("students-included", true, "Last name", true);
        using var json = JsonDocument.Parse("""
            {"x-ingress":{"collection":"prior-file"},
             "properties":{"SURNAME_0":{"x-display":{"label":"Last name"}},"LAESTAB_0":{}}}
            """);
        var prior = Service().ParseDefinition("prior-file", null, json.RootElement);
        var rows = new List<Dictionary<string, string>>
        {
            new() { ["SURNAME_0"] = "Watkins", ["LAESTAB_0"] = "1234567" }
        };

        var datasets = Service().Define(rows, [included, prior]);

        Assert.Empty(datasets[0].Rows);
        Assert.Single(datasets[1].Rows);
    }

    [Fact]
    public void A_row_that_ties_between_two_schemas_is_shown_by_neither()
    {
        // No DATASET, no INCLUDED marker to break the tie by name or inclusion, and
        // both schemas share the same field names, so both score the row's two populated fields
        // equally. Guessing here would put a pupil's record under the wrong dataset.
        var first = Definition("students-a", true, "Last name", true);
        var second = Definition("students-b", true, "Last name", true);
        var rows = new List<Dictionary<string, string>>
        {
            new() { ["SURNAME"] = "Watkins", ["LAESTAB"] = "1234567" }
        };

        var datasets = Service().Define(rows, [first, second]);

        Assert.All(datasets, d => Assert.Empty(d.Rows));
    }

    [Fact]
    public void Vertical_view_lists_visible_fields_in_order_with_the_records_values()
    {
        var definition = SummaryDefinition("vertical");
        var rows = new List<Dictionary<string, string>>
        {
            new() { ["LAESTAB"] = "8412009", ["TALLPUP_1618"] = "48", ["TALEVPUP_1618"] = "" }
        };

        var view = Service().BuildVertical(rows, definition);

        Assert.Equal("Summary", view.Label);
        Assert.Equal("summary.csv", view.FileName);
        Assert.Equal(
            [("Number of students", "48"), ("A level students", ""), ("Average point score", "")],
            view.Fields.Select(f => (f.Label, f.Value)));
    }

    [Fact]
    public void Vertical_view_uses_the_first_record_when_a_school_has_more_than_one()
    {
        var rows = new List<Dictionary<string, string>>
        {
            new() { ["TALLPUP_1618"] = "48" },
            new() { ["TALLPUP_1618"] = "99" }
        };

        var view = Service().BuildVertical(rows, SummaryDefinition("vertical"));

        Assert.Equal("48", view.Fields[0].Value);
    }

    [Fact]
    public void Vertical_view_has_no_fields_when_a_school_has_no_record()
    {
        var view = Service().BuildVertical([], SummaryDefinition("vertical"));

        Assert.Empty(view.Fields);
    }

    [Fact]
    public void Vertical_view_shows_the_fields_under_the_schemas_groups_in_group_order()
    {
        var definition = GroupedDefinition(
            ("LAESTAB", null), ("PUPILS", "cohort"), ("SCORE", "progress"), ("BOYS", "cohort"));
        var rows = new List<Dictionary<string, string>>
        {
            new() { ["LAESTAB"] = "8412009", ["PUPILS"] = "30", ["SCORE"] = "1.10", ["BOYS"] = "14" }
        };

        var view = Service().BuildVertical(rows, definition);

        Assert.Equal([null, "Cohort", "Progress"], view.Sections.Select(s => s.Title));
        Assert.Equal(["LAESTAB"], view.Sections[0].Fields.Select(f => f.Label));
        Assert.Equal(["PUPILS", "BOYS"], view.Sections[1].Fields.Select(f => f.Label));
        Assert.Equal([("SCORE", "1.10")], view.Sections[2].Fields.Select(f => (f.Label, f.Value)));
    }

    [Fact]
    public void Vertical_view_leaves_out_a_group_with_no_field()
    {
        var definition = GroupedDefinition(("PUPILS", "cohort"));

        var view = Service().BuildVertical([new() { ["PUPILS"] = "30" }], definition);

        Assert.Equal(["Cohort"], view.Sections.Select(s => s.Title));
    }

    [Fact]
    public void Vertical_view_is_ungrouped_when_a_field_names_a_group_the_schema_does_not_declare()
    {
        // Fail closed: a typo in a group key must not hide the field.
        var definition = GroupedDefinition(("PUPILS", "cohort"), ("SCORE", "progres"));

        var view = Service().BuildVertical([new() { ["PUPILS"] = "30", ["SCORE"] = "1.10" }], definition);

        Assert.Empty(definition.Groups);
        Assert.Empty(view.Sections);
        Assert.Equal(["PUPILS", "SCORE"], view.Fields.Select(f => f.Label));
    }

    [Fact]
    public void Vertical_view_is_ungrouped_when_a_field_with_no_group_comes_after_a_grouped_field()
    {
        // A field with no group shows above the first group. One placed later has lost its group.
        var definition = GroupedDefinition(("PUPILS", "cohort"), ("SCORE", null));

        var view = Service().BuildVertical([new() { ["PUPILS"] = "30", ["SCORE"] = "1.10" }], definition);

        Assert.Empty(view.Sections);
        Assert.Equal(["PUPILS", "SCORE"], view.Fields.Select(f => f.Label));
    }

    [Fact]
    public void Vertical_view_has_no_sections_when_a_school_has_no_record()
    {
        var view = Service().BuildVertical([], GroupedDefinition(("PUPILS", "cohort")));

        Assert.Empty(view.Sections);
    }

    [Fact]
    public void Vertical_view_shows_sub_groups_under_their_group_in_declared_order()
    {
        // A group that declares sub-groups shows one sub-heading per sub-group, in the order
        // the schema lists them.
        var definition = SubGroupedDefinition("""
            [
              { "key": "cohort", "title": "Cohort", "subgroups": [
                { "key": "pupils", "title": "Pupils" },
                { "key": "boys", "title": "Boys" } ] },
              { "key": "progress", "title": "Progress", "subgroups": [
                { "key": "score", "title": "Score" } ] }
            ]
            """,
            ("PUPILS", "cohort", "pupils"),
            ("SCORE", "progress", "score"),
            ("BOYS", "cohort", "boys"));
        var rows = new List<Dictionary<string, string>>
        {
            new() { ["PUPILS"] = "30", ["SCORE"] = "1.10", ["BOYS"] = "14" }
        };

        var view = Service().BuildVertical(rows, definition);

        Assert.Equal(["Cohort", "Progress"], view.Sections.Select(s => s.Title));
        Assert.Equal(["Pupils", "Boys"], view.Sections[0].SubSections.Select(s => s.Title));
        Assert.Equal(["PUPILS"], view.Sections[0].SubSections[0].Fields.Select(f => f.Label));
        Assert.Equal(["BOYS"], view.Sections[0].SubSections[1].Fields.Select(f => f.Label));
        Assert.Equal(["SCORE"], view.Sections[1].SubSections[0].Fields.Select(f => f.Label));
    }

    [Fact]
    public void Vertical_view_collects_fields_by_sub_group_key_not_schema_position()
    {
        // A field shows under the sub-group it names, wherever it sits in the schema.
        var definition = SubGroupedDefinition("""
            [ { "key": "cohort", "title": "Cohort", "subgroups": [
              { "key": "pupils", "title": "Pupils" },
              { "key": "boys", "title": "Boys" } ] } ]
            """,
            ("BOYS", "cohort", "boys"),
            ("PUPILS", "cohort", "pupils"),
            ("GIRLS", "cohort", "boys"));
        var rows = new List<Dictionary<string, string>>
        {
            new() { ["BOYS"] = "14", ["PUPILS"] = "30", ["GIRLS"] = "16" }
        };

        var view = Service().BuildVertical(rows, definition);

        Assert.Equal([("Pupils", ["PUPILS"]), ("Boys", ["BOYS", "GIRLS"])],
            view.Sections[0].SubSections.Select(s => (s.Title, s.Fields.Select(f => f.Label).ToList())));
    }

    [Fact]
    public void Vertical_view_leaves_out_a_sub_group_with_no_field()
    {
        var definition = SubGroupedDefinition("""
            [ { "key": "cohort", "title": "Cohort", "subgroups": [
              { "key": "pupils", "title": "Pupils" },
              { "key": "boys", "title": "Boys" } ] } ]
            """,
            ("PUPILS", "cohort", "pupils"));

        var view = Service().BuildVertical([new() { ["PUPILS"] = "30" }], definition);

        Assert.Equal(["Pupils"], view.Sections[0].SubSections.Select(s => s.Title));
    }

    [Fact]
    public void Vertical_view_leaves_out_a_group_whose_sub_groups_have_no_field()
    {
        var definition = SubGroupedDefinition("""
            [
              { "key": "cohort", "title": "Cohort", "subgroups": [
                { "key": "pupils", "title": "Pupils" } ] },
              { "key": "progress", "title": "Progress", "subgroups": [
                { "key": "score", "title": "Score" } ] }
            ]
            """,
            ("SCORE", "progress", "score"));

        var view = Service().BuildVertical([new() { ["SCORE"] = "1.10" }], definition);

        Assert.Equal(["Progress"], view.Sections.Select(s => s.Title));
    }

    [Fact]
    public void Vertical_view_keeps_a_one_level_group_flat()
    {
        var definition = GroupedDefinition(("LAESTAB", null), ("PUPILS", "cohort"), ("SCORE", "progress"));

        var view = Service().BuildVertical(
            [new() { ["LAESTAB"] = "8412009", ["PUPILS"] = "30", ["SCORE"] = "1.10" }], definition);

        Assert.Empty(view.Sections[1].SubSections);
        Assert.Equal(["PUPILS"], view.Sections[1].Fields.Select(f => f.Label));
    }

    [Fact]
    public void Vertical_view_shows_ungrouped_lead_fields_above_the_first_sub_grouped_section()
    {
        // The school's identifiers show first, with no title, like KS4 Autumn.
        var definition = SubGroupedDefinition("""
            [ { "key": "cohort", "title": "Cohort", "subgroups": [
              { "key": "pupils", "title": "Pupils" } ] } ]
            """,
            ("LAESTAB", null, null),
            ("CAMPID", null, null),
            ("PUPILS", "cohort", "pupils"));
        var rows = new List<Dictionary<string, string>>
        {
            new() { ["LAESTAB"] = "8412009", ["CAMPID"] = "101", ["PUPILS"] = "30" }
        };

        var view = Service().BuildVertical(rows, definition);

        Assert.Equal([null, "Cohort"], view.Sections.Select(s => s.Title));
        Assert.Equal(["LAESTAB", "CAMPID"], view.Sections[0].Fields.Select(f => f.Label));
        Assert.Empty(view.Sections[0].SubSections);
        Assert.Equal(["Pupils"], view.Sections[1].SubSections.Select(s => s.Title));
    }

    [Fact]
    public void Vertical_view_is_ungrouped_when_a_field_names_a_sub_group_the_group_does_not_declare()
    {
        // Fail closed: a typo in a sub-group key must not hide the field.
        var definition = SubGroupedDefinition("""
            [ { "key": "cohort", "title": "Cohort", "subgroups": [
              { "key": "pupils", "title": "Pupils" } ] } ]
            """,
            ("PUPILS", "cohort", "pupils"),
            ("SCORE", "cohort", "progress"));

        var view = Service().BuildVertical([new() { ["PUPILS"] = "30", ["SCORE"] = "1.10" }], definition);

        Assert.Empty(definition.Groups);
        Assert.Empty(view.Sections);
        Assert.Equal(["PUPILS", "SCORE"], view.Fields.Select(f => f.Label));
    }

    [Fact]
    public void Vertical_view_is_ungrouped_when_a_field_names_a_sub_group_without_a_group()
    {
        var definition = SubGroupedDefinition("""
            [ { "key": "cohort", "title": "Cohort", "subgroups": [
              { "key": "pupils", "title": "Pupils" } ] } ]
            """,
            ("PUPILS", "cohort", "pupils"),
            ("SCORE", null, "pupils"));

        var view = Service().BuildVertical([new() { ["PUPILS"] = "30", ["SCORE"] = "1.10" }], definition);

        Assert.Empty(definition.Groups);
        Assert.Empty(view.Sections);
        Assert.Equal(["PUPILS", "SCORE"], view.Fields.Select(f => f.Label));
    }

    [Fact]
    public void Vertical_view_is_ungrouped_when_a_field_under_a_sub_grouped_group_names_no_sub_group()
    {
        var definition = SubGroupedDefinition("""
            [ { "key": "cohort", "title": "Cohort", "subgroups": [
              { "key": "pupils", "title": "Pupils" } ] } ]
            """,
            ("PUPILS", "cohort", "pupils"),
            ("SCORE", "cohort", null));

        var view = Service().BuildVertical([new() { ["PUPILS"] = "30", ["SCORE"] = "1.10" }], definition);

        Assert.Empty(definition.Groups);
        Assert.Empty(view.Sections);
        Assert.Equal(["PUPILS", "SCORE"], view.Fields.Select(f => f.Label));
    }

    [Theory]
    [InlineData(null, "DfE number", "Mobility", "Pupils", "Score", "Prior attainment", "Independent only")]
    [InlineData("state", "DfE number", "Mobility", "Pupils", "Score", "Prior attainment")]
    [InlineData("independent", "DfE number", "Pupils", "Score", "Prior attainment", "Independent only")]
    [InlineData("fe-college", "DfE number", "Pupils", "Prior attainment")]
    [InlineData("non-maintained-special", "DfE number", "Pupils", "Prior attainment")]
    public void Vertical_view_keeps_the_fields_the_summary_csv_declares(string? summaryCsv, params string[] expected)
    {
        // No key is no filter. A field the summary CSV does not declare is left out even when the
        // record carries a value for it: TNMOB is populated but the row is an independent school.
        var view = Service().BuildVertical(SummaryCsvRows(), SummaryCsvDefinition(), summaryCsv);

        Assert.Equal(expected, view.Fields.Select(f => f.Label));
    }

    [Theory]
    [InlineData("state", null, "Cohort", "Progress")]
    [InlineData("independent", null, "Cohort", "Progress", "Independent only")]
    public void Vertical_view_drops_a_group_heading_the_summary_csv_keeps_no_field_in(string? summaryCsv, params string?[] expectedTitles)
    {
        var view = Service().BuildVertical(SummaryCsvRows(), SummaryCsvDefinition(), summaryCsv);

        Assert.Equal(expectedTitles, view.Sections.Select(s => s.Title));
    }

    [Fact]
    public void Vertical_view_shows_no_field_and_exports_no_column_for_no_summary_csv()
    {
        // Fail closed: an unknown establishment type, or an impersonated establishment with no
        // report type, must not fall back to the full report.
        var view = Service().BuildVertical(SummaryCsvRows(), SummaryCsvDefinition(), SummaryCsv.None);

        Assert.Empty(view.Fields);
        Assert.Empty(view.Sections);
        Assert.Empty(view.Dataset.Columns);
        Assert.Empty(view.Dataset.CsvColumns);
    }

    [Fact]
    public void Vertical_view_dropped_summary_csv_fields_leave_their_group_fields_in_order()
    {
        var view = Service().BuildVertical(SummaryCsvRows(), SummaryCsvDefinition(), "independent");

        // DfE number leads with no title; the cohort group keeps only Pupils, and Mobility's
        // place in the order is gone.
        Assert.Equal(["DfE number"], view.Sections[0].Fields.Select(f => f.Label));
        Assert.Equal(["Pupils"], view.Sections[1].Fields.Select(f => f.Label));
        Assert.Equal([("Score", "1.10"), ("Prior attainment", "")],
            view.Sections[2].Fields.Select(f => (f.Label, f.Value)));
    }

    [Fact]
    public void Vertical_view_shows_a_summary_csv_field_with_a_blank_NA_or_suppressed_value()
    {
        var rows = new List<Dictionary<string, string>>
        {
            new() { ["LAESTAB"] = "8412009", ["TNMOB"] = "+", ["PUPILS"] = "30", ["SCORE"] = "NA", ["BLANK"] = "" }
        };

        var view = Service().BuildVertical(rows, SummaryCsvDefinition(), "state");

        Assert.Equal([("Mobility", "+"), ("Pupils", "30"), ("Score", "NA"), ("Prior attainment", "")],
            view.Fields.Skip(1).Select(f => (f.Label, f.Value)));
    }

    [Fact]
    public void Vertical_view_without_summary_csvs_is_unchanged_for_every_summary_csv_key()
    {
        var definition = SummaryDefinition("vertical");
        var rows = new List<Dictionary<string, string>>
        {
            new() { ["LAESTAB"] = "8412009", ["TALLPUP_1618"] = "48", ["TALEVPUP_1618"] = "" }
        };
        var baseline = Service().BuildVertical(rows, definition);

        foreach (var summaryCsv in new[] { "state", "independent", "fe-college", "non-maintained-special", SummaryCsv.None })
        {
            var view = Service().BuildVertical(rows, definition, summaryCsv);

            Assert.Equal(baseline.Fields.Select(f => (f.Label, f.Value)),
                view.Fields.Select(f => (f.Label, f.Value)));
            Assert.Equal(baseline.Dataset.CsvColumns.Select(c => c.Field),
                view.Dataset.CsvColumns.Select(c => c.Field));
        }
    }

    [Theory]
    [InlineData("state", "LAESTAB", "TNMOB", "PUPILS", "SCORE", "BLANK")]
    [InlineData("independent", "LAESTAB", "PUPILS", "SCORE", "BLANK", "ONLYIND")]
    public void Vertical_view_csv_columns_are_the_fields_the_summary_csv_declares(string? summaryCsv, params string[] expectedFields)
    {
        // The DfE number exports for every summary CSV even though the page hides it: it declares
        // no summary CSVs. Mobility stays out of the independent download, as it stays off the page.
        var view = Service().BuildVertical(SummaryCsvRows(), SummaryCsvDefinition(), summaryCsv);

        Assert.Equal(expectedFields, view.Dataset.CsvColumns.Select(c => c.Field));
        var csv = System.Text.Encoding.UTF8.GetString(Service().Csv(view.Dataset));
        var header = csv.Split(Environment.NewLine)[0];
        Assert.Equal(string.Join(',', view.Dataset.CsvColumns.Select(c => c.Heading)), header);
    }

    // Each field's label is its name. The fields are in display order.
    private static ExerciseDataset GroupedDefinition(params (string Field, string? Group)[] fields)
    {
        var properties = string.Join(",", fields.Select((f, i) =>
            $$"""
              "{{f.Field}}": { "x-display": { "label": "{{f.Field}}", "order": {{i}}{{(f.Group is null ? "" : $", \"group\": \"{f.Group}\"")}} } }
              """));
        var schema = $$"""
            {
              "x-ingress": { "collection": "summary" },
              "x-display": { "section": "Summary", "groups": [
                { "key": "cohort", "title": "Cohort" },
                { "key": "progress", "title": "Progress" } ] },
              "properties": { {{properties}} }
            }
            """;
        using var json = JsonDocument.Parse(schema);
        return Service().ParseDefinition("summary", null, json.RootElement);
    }

    // As GroupedDefinition, but each field may also name a sub-group, and the groups list is
    // given whole, so a test declares its sub-groups.
    private static ExerciseDataset SubGroupedDefinition(string groups,
        params (string Field, string? Group, string? SubGroup)[] fields)
    {
        var properties = string.Join(",", fields.Select((f, i) =>
        {
            var display = $"\"label\": \"{f.Field}\", \"order\": {i}";
            if (f.Group is not null) display += $", \"group\": \"{f.Group}\"";
            if (f.SubGroup is not null) display += $", \"subgroup\": \"{f.SubGroup}\"";
            return $"\"{f.Field}\": {{ \"x-display\": {{ {display} }} }}";
        }));
        var schema = $$"""
            {
              "x-ingress": { "collection": "summary" },
              "x-display": { "section": "Summary", "groups": {{groups}} },
              "properties": { {{properties}} }
            }
            """;
        using var json = JsonDocument.Parse(schema);
        return Service().ParseDefinition("summary", null, json.RootElement);
    }

    [Fact]
    public void Csv_columns_fall_back_to_the_sheets_own_variant_when_there_is_no_default()
    {
        // The students sheets key their columns "provisional-revised"/"retention" with no
        // "default"; a schema may use any workbook variant names.
        var definition = SummaryDefinition("vertical");
        var csv = System.Text.Encoding.UTF8.GetString(Service().Csv(
            definition with { Rows = [new Dictionary<string, string> { ["LAESTAB"] = "8412009", ["TALLPUP_1618"] = "48" }] }));

        Assert.StartsWith("DfE number,Students", csv);
        Assert.Contains("8412009,48", csv);
    }

    [Fact]
    public void A_schema_that_names_its_column_variant_exports_only_that_variants_columns()
    {
        // #841: the Autumn included students file carried the fields that have a retention
        // letter only, because each field fell back to whatever variant it had.
        using var json = JsonDocument.Parse("""
            {
              "x-ingress": { "collection": "students-included" },
              "x-download": { "fileName": "students.csv", "columnVariant": "provisional-revised" },
              "properties": {
                "CYPMD_ID": { "x-csv": { "columns": { "provisional-revised": "A", "retention": "A" }, "heading": "CYPMD ID" } },
                "P_INCL_aims": { "x-csv": { "columns": { "retention": "I" }, "heading": "Aims flag" } },
                "attendance_year_0": { "x-csv": { "columns": { "provisional-revised": "I", "retention": "K" }, "heading": "Included" } },
                "cypmd_pk": { "x-csv": { "columns": {}, "heading": "cypmd_pk" } },
                "NO_CSV_ENTRY": { "type": "string" }
              }
            }
            """);

        var definition = Service().ParseDefinition("students", true, json.RootElement);

        Assert.Equal(["CYPMD_ID", "attendance_year_0"], definition.CsvColumns.Select(c => c.Field));
    }

    [Fact]
    public void Supplier_dates_are_shown_and_downloaded_as_day_month_year()
    {
        // LDS supplies DOB and ENTRYDAT as YYYY-MM-DD; schools read them as DD/MM/YYYY.
        using var json = JsonDocument.Parse("""
            {
              "x-ingress": { "collection": "pupils" },
              "properties": {
                "SURNAME": { "x-display": { "label": "Last name", "visible": true, "order": 0, "searchable": true },
                             "x-csv": { "columns": { "default": "A" }, "heading": "Surname" } },
                "DOB": { "x-display": { "label": "Date of birth", "visible": true, "order": 1 },
                         "x-csv": { "columns": { "default": "B" }, "heading": "Date of birth" } },
                "ENTRYDAT": { "x-display": { "label": "Admission date", "visible": true, "order": 2 },
                              "x-csv": { "columns": { "default": "C" }, "heading": "Admission date" } }
              }
            }
            """);
        var definition = Service().ParseDefinition("pupils", null, json.RootElement);
        var rows = new List<Dictionary<string, string>>
        {
            new() { ["SURNAME"] = "Smith", ["DOB"] = "2010-01-31", ["ENTRYDAT"] = "2021-09-01" }
        };

        var view = Service().BuildTable(rows, [definition], null, null, 0, 10);
        var csv = System.Text.Encoding.UTF8.GetString(Service().Csv(view.Selected));
        var vertical = Service().BuildVertical(rows, definition);

        Assert.Equal("31/01/2010", view.Rows[0]["DOB"]);
        Assert.Equal("01/09/2021", view.Rows[0]["ENTRYDAT"]);
        Assert.Contains("Smith,31/01/2010,01/09/2021", csv);
        Assert.Equal(["Smith", "31/01/2010", "01/09/2021"], vertical.Fields.Select(f => f.Value));
    }

    [Fact]
    public void Datasets_are_listed_in_the_schemas_selector_order_whatever_order_the_files_were_added()
    {
        // #841: an admin added the non-included file first, and schools saw it listed first.
        var nonIncluded = Ordered("students-non-included", 1);
        var previous = Ordered("students-previously-published", 2);
        var included = Ordered("students-included", 0);

        var view = Service().BuildTable([], [nonIncluded, previous, included], null, null, 0, 10);

        Assert.Equal(["students-included", "students-non-included", "students-previously-published"],
            view.Datasets.Select(d => d.Key));
        Assert.Equal("students-included", view.Selected.Key);
    }

    [Fact]
    public void A_schema_with_no_selector_order_comes_after_those_that_have_one_in_the_order_added()
    {
        var first = Ordered("first-added", null);
        var second = Ordered("second-added", null);
        var ordered = Ordered("ordered", 0);

        var view = Service().BuildTable([], [first, second, ordered], null, null, 0, 10);

        Assert.Equal(["ordered", "first-added", "second-added"], view.Datasets.Select(d => d.Key));
    }

    [Fact]
    public void A_download_neutralises_a_schema_heading_and_a_value_and_keeps_a_signed_number()
    {
        using var json = JsonDocument.Parse("""
            {
              "x-ingress": { "collection": "pupils" },
              "properties": {
                "SURNAME": { "x-csv": { "columns": { "default": "A" }, "heading": "=Surname" } },
                "PROGRESS": { "x-csv": { "columns": { "default": "B" }, "heading": "Progress" } }
              }
            }
            """);
        var definition = Service().ParseDefinition("pupils", null, json.RootElement);

        var csv = System.Text.Encoding.UTF8.GetString(Service().Csv(definition with
        {
            Rows = [new Dictionary<string, string> { ["SURNAME"] = "@Smith", ["PROGRESS"] = "-1.20" }]
        }));

        Assert.Equal(string.Concat("'=Surname,Progress", Environment.NewLine, "'@Smith,-1.20", Environment.NewLine), csv);
    }

    private static ExerciseDataset Ordered(string key, int? selectorOrder)
    {
        var order = selectorOrder is { } value ? $", \"selectorOrder\": {value}" : "";
        using var json = JsonDocument.Parse($$"""
            {
              "x-ingress": { "collection": "{{key}}" },
              "x-display": { "section": "{{key}}"{{order}} },
              "x-download": { "fileName": "{{key}}.csv" },
              "properties": {
                "SURNAME": {
                  "x-display": { "label": "Last name", "visible": true, "order": 0, "searchable": true },
                  "x-csv": { "columns": { "default": "A" }, "heading": "Surname" }
                }
              }
            }
            """);
        return Service().ParseDefinition(key, null, json.RootElement);
    }

    private static ExerciseDataset SummaryDefinition(string layout)
    {
        var schema = $$"""
            {
              "x-ingress": { "collection": "summary" },
              "x-display": { "section": "Summary", "layout": "{{layout}}" },
              "x-download": { "fileName": "summary.csv" },
              "properties": {
                "LAESTAB": { "x-display": { "label": "DfE number", "visible": false },
                             "x-csv": { "columns": { "autumn": "A" }, "heading": "DfE number" } },
                "TAPS_1618": { "x-display": { "label": "Average point score", "order": 2 },
                               "x-csv": { "columns": {} } },
                "TALLPUP_1618": { "x-display": { "label": "Number of students", "order": 0 },
                                  "x-csv": { "columns": { "autumn": "B", "retention": "C" }, "heading": "Students" } },
                "TALEVPUP_1618": { "x-display": { "label": "A level students", "order": 1 } }
              }
            }
            """;
        using var json = JsonDocument.Parse(schema);
        return Service().ParseDefinition("summary", null, json.RootElement);
    }

    // A summary schema that declares x-summary-csv per field. LAESTAB, PUPILS and BLANK name no
    // summary CSVs, so they sit in every summary CSV; TNMOB sits in the state summary CSV only,
    // SCORE in the state and independent ones, and ONLYIND in the independent summary CSV only.
    private static ExerciseDataset SummaryCsvDefinition()
    {
        var schema = """
            {
              "x-ingress": { "collection": "summary" },
              "x-display": { "section": "Summary", "groups": [
                { "key": "cohort", "title": "Cohort" },
                { "key": "progress", "title": "Progress" },
                { "key": "indonly", "title": "Independent only" } ] },
              "x-download": { "fileName": "summary.csv" },
              "properties": {
                "LAESTAB": { "x-display": { "label": "DfE number" },
                             "x-csv": { "columns": { "default": "A" }, "heading": "DfE number" } },
                "TNMOB": { "x-display": { "label": "Mobility", "order": 1, "group": "cohort" },
                           "x-summary-csv": ["state"],
                           "x-csv": { "columns": { "default": "B" }, "heading": "Mobility" } },
                "PUPILS": { "x-display": { "label": "Pupils", "order": 2, "group": "cohort" },
                            "x-csv": { "columns": { "default": "C" }, "heading": "Pupils" } },
                "SCORE": { "x-display": { "label": "Score", "order": 3, "group": "progress" },
                           "x-summary-csv": ["state", "independent"],
                           "x-csv": { "columns": { "default": "D" }, "heading": "Score" } },
                "BLANK": { "x-display": { "label": "Prior attainment", "order": 4, "group": "progress" },
                           "x-csv": { "columns": { "default": "E" }, "heading": "Prior attainment" } },
                "ONLYIND": { "x-display": { "label": "Independent only", "order": 5, "group": "indonly" },
                             "x-summary-csv": ["independent"],
                             "x-csv": { "columns": { "default": "F" }, "heading": "Independent only" } }
              }
            }
            """;
        using var json = JsonDocument.Parse(schema);
        return Service().ParseDefinition("summary", null, json.RootElement);
    }

    private static List<Dictionary<string, string>> SummaryCsvRows() => new()
    {
        new() { ["LAESTAB"] = "8412009", ["TNMOB"] = "1", ["PUPILS"] = "30",
                ["SCORE"] = "1.10", ["BLANK"] = "", ["ONLYIND"] = "7" }
    };

    private static ExerciseDataset Definition(string key, bool included, string surnameLabel, bool showLaestab)
    {
        var schema = $$"""
            {
              "x-ingress": { "collection": "{{key}}" },
              "x-display": { "section": "{{key}}" },
              "x-download": { "fileName": "{{key}}.csv" },
              "properties": {
                "SURNAME": {
                  "x-display": { "label": "{{surnameLabel}}", "visible": true, "order": 0, "searchable": true },
                  "x-csv": { "columns": { "default": "A" }, "heading": "Surname" }
                },
                "LAESTAB": {
                  "x-display": { "label": "DfE number", "visible": {{showLaestab.ToString().ToLowerInvariant()}}, "order": 1 },
                  "x-csv": { "columns": { "default": "B" }, "heading": "DfE number" }
                }
              }
            }
            """;
        using var json = JsonDocument.Parse(schema);
        return Service().ParseDefinition(key, included, json.RootElement);
    }
}
