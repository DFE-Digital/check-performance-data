namespace DfE.CheckPerformanceData.Application.Queue;

/// <summary>Reads the admin settings that control the dead-letter email alert.</summary>
public static class DeadLetterAlert
{
    public const int MinIntervalHours = 1;
    public const int MaxIntervalHours = 720;

    public static TimeSpan ResolveInterval(int configuredHours) =>
        TimeSpan.FromHours(Math.Clamp(configuredHours, MinIntervalHours, MaxIntervalHours));

    public static IReadOnlyList<string> ParseRecipients(string csv) =>
        csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}
