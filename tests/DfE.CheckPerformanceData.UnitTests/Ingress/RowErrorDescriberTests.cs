using DfE.CheckPerformanceData.Infrastructure.Ingress;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Schema;

namespace DfE.CheckPerformanceData.Application.UnitTests.Ingress;

public sealed class RowErrorDescriberTests
{
    private const string Secret = "Walktest-Secret";

    private static IReadOnlyList<RowErrorDescription> Describe(string property, string rowsJson, string required = "")
    {
        var schema = JSchema.Parse($$"""
            { "type": "object", "required": [{{required}}], "properties": { {{property}} } }
            """);
        var rows = new JSchema { Type = JSchemaType.Array, Items = { schema } };
        JArray.Parse(rowsJson).IsValid(rows, out IList<ValidationError> errors);
        return [.. errors.Select(RowErrorDescriber.Describe)];
    }

    [Fact]
    public void An_error_names_the_row_index_and_the_field()
    {
        var error = Assert.Single(Describe("\"URN\": { \"type\": \"integer\" }", """[{ "URN": 1 }, { "URN": "x" }]"""));

        Assert.Equal(1, error.RowIndex);
        Assert.Equal(["URN"], error.Fields);
    }

    [Fact]
    public void A_field_name_with_a_space_is_read_from_the_path()
    {
        var error = Assert.Single(Describe("\"Short Desc\": { \"type\": \"integer\" }", """[{ "Short Desc": "x" }]"""));

        Assert.Equal(0, error.RowIndex);
        Assert.Equal(["Short Desc"], error.Fields);
    }

    [Theory]
    [InlineData("\"\"", "The cell is empty. Expected a whole number.")]
    [InlineData("\"  \"", "The cell is empty. Expected a whole number.")]
    [InlineData("null", "There is no value. Expected a whole number.")]
    [InlineData("\"abc\"", "The value has the wrong type. Expected a whole number.")]
    public void A_type_error_says_whether_the_cell_is_empty(string cell, string problem)
    {
        var error = Assert.Single(Describe("\"URN\": { \"type\": \"integer\" }", $$"""[{ "URN": {{cell}} }]"""));

        Assert.Equal(problem, error.Problem);
    }

    [Theory]
    [InlineData("[\"integer\", \"null\"]", "\"abc\"", "a whole number")]
    [InlineData("[\"number\", \"null\"]", "\"abc\"", "a number")]
    [InlineData("[\"boolean\", \"null\"]", "\"abc\"", "true or false")]
    [InlineData("[\"integer\", \"boolean\"]", "\"abc\"", "a whole number or true or false")]
    [InlineData("\"string\"", "1", "text")]
    public void A_type_error_names_the_types_that_the_schema_allows(string type, string cell, string expected)
    {
        var error = Assert.Single(Describe($$"""
            "FIELD": { "type": {{type}} }
            """, $$"""[{ "FIELD": {{cell}} }]"""));

        Assert.EndsWith($"Expected {expected}.", error.Problem);
    }

    [Fact]
    public void A_missing_column_names_each_missing_field()
    {
        var error = Assert.Single(Describe("\"URN\": { \"type\": \"integer\" }", "[{}]", "\"URN\", \"LAESTAB\""));

        Assert.Equal(0, error.RowIndex);
        Assert.Equal(["URN", "LAESTAB"], error.Fields);
        Assert.Equal("The file has no such column, and the schema requires it.", error.Problem);
    }

    [Theory]
    [InlineData("\"type\": \"string\", \"maxLength\": 5", "The text is too long. Maximum length: 5.")]
    [InlineData("\"type\": \"string\", \"minLength\": 50", "The text is too short. Minimum length: 50.")]
    [InlineData("\"type\": \"string\", \"pattern\": \"^[0-9]{4}$\"", "The text does not match the pattern ^[0-9]{4}$.")]
    [InlineData("\"type\": \"string\", \"format\": \"date\"", "The text is not in the format 'date'.")]
    [InlineData("\"type\": \"string\", \"enum\": [\"A\", \"B\"]", "The value is not in the schema's list of allowed values.")]
    [InlineData("\"type\": \"string\", \"const\": \"A\"", "The value breaks the schema rule 'Const'.")]
    [InlineData("\"anyOf\": [{ \"type\": \"integer\" }, { \"type\": \"boolean\" }]", "The value breaks the schema rule 'AnyOf'.")]
    public void A_text_error_names_the_rule_and_never_the_value(string rule, string problem)
    {
        var error = Assert.Single(Describe($$"""
            "SURNAME": { {{rule}} }
            """, $$"""[{ "SURNAME": "{{Secret}}" }]"""));

        Assert.Equal(problem, error.Problem);
        Assert.DoesNotContain(Secret, string.Join(' ', [.. error.Fields, error.Problem]));
    }

    [Theory]
    [InlineData("\"maximum\": 5", "The number is too large. Maximum: 5.")]
    [InlineData("\"minimum\": 100000", "The number is too small. Minimum: 100000.")]
    public void A_range_error_names_the_limit_and_never_the_value(string rule, string problem)
    {
        var error = Assert.Single(Describe($$"""
            "AGE": { "type": "integer", {{rule}} }
            """, """[{ "AGE": 98765 }]"""));

        Assert.Equal(problem, error.Problem);
        Assert.DoesNotContain("98765", string.Join(' ', [.. error.Fields, error.Problem]));
    }
}
