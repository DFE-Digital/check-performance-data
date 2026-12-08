namespace DfE.CheckPerformanceData.Application.CheckYourPupilData;

/// <summary>
/// Maps the signed-in school's GIAS establishment type to the key of its KS4 autumn
/// summary report.
///
/// The type id comes from the DfE Sign-in <c>organisation_type_id</c> claim, which the
/// journeys already read for independent schools. The claim arrives zero-padded (for
/// example <c>01</c>), so the resolver parses it to an int before comparing.
///
/// The mapping is pinned by #953: GIAS 10 (Other Independent Special School) and 11
/// (Other Independent School) give <see cref="Independent"/>; 18 (Further Education) gives
/// <see cref="FeCollege"/>; 8 (Non-Maintained Special School) gives
/// <see cref="NonMaintainedSpecial"/>. Any other id, a missing id and a non-numeric id
/// give <see cref="State"/> (FR-004). The state report is the superset, so a new GIAS
/// type cannot hide data.
/// </summary>
public static class SummaryReport
{
    public const string State = "state";
    public const string Independent = "independent";
    public const string FeCollege = "fe-college";
    public const string NonMaintainedSpecial = "non-maintained-special";

    public static string For(string? giasTypeId)
    {
        if (!int.TryParse(giasTypeId, out var id))
            return State;

        return id switch
        {
            10 or 11 => Independent,
            18 => FeCollege,
            8 => NonMaintainedSpecial,
            _ => State
        };
    }
}
