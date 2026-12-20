namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// How often a subscriber wants emails about the pages they follow: at once, in one summary
/// each day, or in one summary each week.
/// </summary>
public static class DigestCadence
{
    public const string Immediate = "Immediate";
    public const string Daily = "Daily";
    public const string Weekly = "Weekly";

    /// <summary>True only for an exact, known name. Matching is case-sensitive, like the stored value.</summary>
    public static bool IsKnown(string? value) =>
        value is Immediate or Daily or Weekly;

    /// <summary>
    /// The choice that sends fewer emails: Weekly, then Daily, then Immediate. An unknown value
    /// never wins. The sign-in merge uses it, so a person who asked for less email does not get more.
    /// </summary>
    public static string LessFrequent(string first, string second) =>
        Rank(second) > Rank(first) ? second : first;

    private static int Rank(string value) => value switch
    {
        Weekly => 2,
        Daily => 1,
        Immediate => 0,
        // An unknown value ranks below Immediate, so it never ties with it and never wins.
        _ => -1
    };
}
