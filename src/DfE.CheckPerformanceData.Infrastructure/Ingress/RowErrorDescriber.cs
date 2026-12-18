using System.Globalization;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Schema;

namespace DfE.CheckPerformanceData.Infrastructure.Ingress;

/// <summary>
/// Describes a schema error from its type and the schema's rule. The library's own message quotes
/// the value of the cell, which can be a pupil's name or date of birth, so this never uses it.
/// </summary>
internal static partial class RowErrorDescriber
{
    private static readonly IReadOnlyList<(JSchemaType Type, string Words)> TypeWords =
    [
        (JSchemaType.Integer, "a whole number"),
        (JSchemaType.Number, "a number"),
        (JSchemaType.Boolean, "true or false"),
        (JSchemaType.String, "text"),
    ];

    public static RowErrorDescription Describe(ValidationError error)
    {
        var path = RowPath().Match(error.Path ?? string.Empty);
        int? rowIndex = path.Success ? int.Parse(path.Groups["index"].Value, CultureInfo.InvariantCulture) : null;

        return new RowErrorDescription(rowIndex, Fields(error, path), Problem(error));
    }

    private static IReadOnlyList<string> Fields(ValidationError error, Match path) =>
        error.ErrorType == ErrorType.Required && error.Value is IEnumerable<string> missing ? [.. missing]
        : path.Groups["field"] is { Success: true } field ? [field.Value]
        : [];

    private static string Problem(ValidationError error) => error.ErrorType switch
    {
        ErrorType.Type => $"{TypeProblem(error.Value)} Expected {Expected(error.Schema?.Type)}.",
        ErrorType.Required => "The file has no such column, and the schema requires it.",
        ErrorType.MaximumLength => $"The text is too long. Maximum length: {error.Schema?.MaximumLength}.",
        ErrorType.MinimumLength => $"The text is too short. Minimum length: {error.Schema?.MinimumLength}.",
        ErrorType.Maximum => string.Create(CultureInfo.InvariantCulture, $"The number is too large. Maximum: {error.Schema?.Maximum}."),
        ErrorType.Minimum => string.Create(CultureInfo.InvariantCulture, $"The number is too small. Minimum: {error.Schema?.Minimum}."),
        ErrorType.Pattern => $"The text does not match the pattern {error.Schema?.Pattern}.",
        ErrorType.Format => $"The text is not in the format '{error.Schema?.Format}'.",
        ErrorType.Enum => "The value is not in the schema's list of allowed values.",
        _ => $"The value breaks the schema rule '{error.ErrorType}'."
    };

    private static string TypeProblem(object? value) => value switch
    {
        null => "There is no value.",
        string text when string.IsNullOrWhiteSpace(text) => "The cell is empty.",
        _ => "The value has the wrong type."
    };

    private static string Expected(JSchemaType? type) =>
        string.Join(" or ", TypeWords.Where(t => type?.HasFlag(t.Type) == true).Select(t => t.Words));

    // "[12].URN", "[12]['Short Desc']", or "[12]" for an error of the whole row.
    [GeneratedRegex(@"^\[(?<index>\d+)\](?:\.(?<field>.+)|\['(?<field>.+)'\])?$", RegexOptions.CultureInvariant)]
    private static partial Regex RowPath();
}

/// <param name="RowIndex">The position of the row in the validated array, from 0.</param>
internal sealed record RowErrorDescription(int? RowIndex, IReadOnlyList<string> Fields, string Problem);
