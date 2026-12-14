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
}
