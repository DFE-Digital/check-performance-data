namespace DfE.CheckPerformanceData.Application.AdminRequests;

/// <summary>
/// Why a request got its outcome, in plain English for an admin user (#995). The admin request
/// details page shows it above the technical detail.
/// </summary>
/// <param name="Headline">One sentence that starts "This went to Scrutiny because" or "This was
/// auto approved because". When it ends with a colon, <paramref name="Passed"/> follows it.</param>
/// <param name="ReasonsIntro">Introduces <paramref name="Reasons"/>. Null when there are none.</param>
/// <param name="Reasons">The parts of the closest rule that did not pass, or could not be checked.</param>
/// <param name="PassedIntro">Introduces <paramref name="Passed"/> after the reasons. Null when the
/// headline introduces them.</param>
/// <param name="Passed">The parts of the rule that passed.</param>
public sealed record DecisionNarrative(
    string Headline,
    string? ReasonsIntro,
    IReadOnlyList<string> Reasons,
    string? PassedIntro,
    IReadOnlyList<string> Passed);
