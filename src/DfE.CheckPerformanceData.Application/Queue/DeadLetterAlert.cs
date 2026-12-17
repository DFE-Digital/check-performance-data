namespace DfE.CheckPerformanceData.Application.Queue;

/// <summary>Reads the admin settings that control the dead-letter email alert.</summary>
public static class DeadLetterAlert
{
    public const int MinIntervalHours = 1;
    public const int MaxIntervalHours = 720;

    /// <summary>Limits the configured hours to the minimum and maximum interval.</summary>
    public static TimeSpan ResolveInterval(int configuredHours) =>
        TimeSpan.FromHours(Math.Clamp(configuredHours, MinIntervalHours, MaxIntervalHours));

    /// <summary>Splits a comma-separated list; trims, drops blanks and removes repeats, ignoring case.</summary>
    public static IReadOnlyList<string> ParseRecipients(string csv) =>
        csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}
