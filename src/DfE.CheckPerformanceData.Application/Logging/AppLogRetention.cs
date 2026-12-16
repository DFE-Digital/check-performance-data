namespace DfE.CheckPerformanceData.Application.Logging;

/// <summary>Bounds that stop an admin setting from switching log retention off or setting it to zero.</summary>
public static class AppLogRetention
{
    public const int MinDays = 1;
    public const int MaxDays = 90;

    public static int ClampDays(int configured) => Math.Clamp(configured, MinDays, MaxDays);
}
