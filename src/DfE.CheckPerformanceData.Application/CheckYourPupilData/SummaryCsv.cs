namespace DfE.CheckPerformanceData.Application.CheckYourPupilData;

/// <summary>
/// Maps the signed-in school's GIAS establishment type to the key of its KS4 autumn
/// summary CSV.
///
/// The type id comes from the DfE Sign-in <c>organisation_type_id</c> claim, which the
/// journeys already read for independent schools. The claim arrives zero-padded (for
/// example <c>01</c>), so the resolver parses it to an int before comparing.
///
/// The mapping comes from the GIAS code set that the supplier specification uses:
/// <list type="bullet">
/// <item>state schools: 1, 2, 3, 5, 6, 7, 12, 28, 33, 34, 35, 36, 40, 41 and 44;</item>
/// <item>independent schools: 10 and 11;</item>
/// <item>FE colleges: 18;</item>
/// <item>non-maintained special schools: 8.</item>
/// </list>
/// Every other id, a missing id and a non-numeric id give <see cref="None"/>. The service
/// shows no summary fields for <see cref="None"/>, so an unknown type cannot see a report
/// that is not its own. <see cref="Keys"/> lists every valid key.
/// </summary>
public static class SummaryCsv
{
    public const string State = "state";
    public const string Independent = "independent";
    public const string FeCollege = "fe-college";
    public const string NonMaintainedSpecial = "non-maintained-special";

    /// <summary>
    /// The key that matches no summary CSV. A field declares the summary CSVs it belongs to,
    /// so a field set that includes this key is empty. Use it when the type is unknown, or
    /// when an impersonated establishment has no report type.
    /// </summary>
    public const string None = "none";

    /// <summary>Every valid summary CSV key, including <see cref="None"/>.</summary>
    public static readonly IReadOnlyList<string> Keys =
        [State, Independent, FeCollege, NonMaintainedSpecial, None];

    /// <summary>True when <paramref name="key"/> names one of <see cref="Keys"/>.</summary>
    public static bool IsKey(string? key) =>
        key is not null && Keys.Contains(key, StringComparer.Ordinal);

    public static string For(string? giasTypeId)
    {
        if (!int.TryParse(giasTypeId, out var id))
            return None;

        return id switch
        {
            1 or 2 or 3 or 5 or 6 or 7 or 12 or 28 or 33 or 34 or 35 or 36 or 40 or 41 or 44 => State,
            10 or 11 => Independent,
            18 => FeCollege,
            8 => NonMaintainedSpecial,
            _ => None
        };
    }
}
