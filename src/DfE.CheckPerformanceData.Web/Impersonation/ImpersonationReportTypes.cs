using DfE.CheckPerformanceData.Application.CheckYourPupilData;

namespace DfE.CheckPerformanceData.Web.Impersonation;

/// <summary>
/// The report types an admin may choose when impersonating. The value is a summary CSV key from
/// <see cref="SummaryCsv"/>. No sign-in establishment type exists for another school, so the admin
/// chooses the report the supplier made for it.
/// </summary>
public static class ImpersonationReportTypes
{
    public static readonly IReadOnlyList<(string Value, string Label, string Hint)> All =
    [
        (SummaryCsv.State, "State-funded school",
            "The full report. This includes academies, free schools, special schools and pupil referral units."),
        (SummaryCsv.Independent, "Independent school", "The report for an independent school."),
        (SummaryCsv.FeCollege, "FE college", "The report for a further education college."),
        (SummaryCsv.NonMaintainedSpecial, "Non-maintained special school",
            "The report for a non-maintained special school."),
        (SummaryCsv.None, "No report", "Show no summary fields. Choose this if you do not know the type.")
    ];

    public static string LabelFor(string? value) =>
        All.FirstOrDefault(option => option.Value == value).Label ?? "No report";
}
