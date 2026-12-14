namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The three ways a person can choose to get emails about pages. The stored value is the name.</summary>
public static class DigestCadences
{
    public const string Immediate = "Immediate";
    public const string Daily = "Daily";
    public const string Weekly = "Weekly";

    /// <summary>True only for an exact, known name. Matching is case-sensitive, like the stored value.</summary>
    public static bool IsKnown(string? value) =>
        value is Immediate or Daily or Weekly;
}
