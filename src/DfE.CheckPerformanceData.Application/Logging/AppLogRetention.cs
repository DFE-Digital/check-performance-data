using System.Globalization;
using DfE.CheckPerformanceData.Application.Settings;

namespace DfE.CheckPerformanceData.Application.Logging;

/// <summary>Bounds that stop an admin setting from switching log retention off, setting it to zero, or stopping the worker.</summary>
public static class AppLogRetention
{
    public const int MinDays = 1;
    public const int MaxDays = 90;
    public const int MaxIntervalMinutes = 1440;

    public static readonly int DefaultIntervalMinutes = int.Parse(
        SettingDefinitions.Find(SettingKeys.AppLogsRetentionIntervalMinutes)!.DefaultValue,
        CultureInfo.InvariantCulture);

    public static int ClampDays(int configured) => Math.Clamp(configured, MinDays, MaxDays);

    public static int ResolveIntervalMinutes(int configured) =>
        configured > 0 ? Math.Min(configured, MaxIntervalMinutes) : DefaultIntervalMinutes;
}
