namespace DfE.CheckPerformanceData.Application.Settings;

// Rules for the "days to wait before deleting" setting. The settings page and any other caller
// use the same check, so the limits live in one place.
public static class UnconfirmedSignupPurgeRules
{
    public const int MaxDays = 365;

    // The shortest wait is the life of the confirm link as configured
    // (NotificationAbuseSettings.ConfirmationLifetime), in whole days rounded up. Any less and a
    // request could be deleted while its link still works.
    public static int MinDays(TimeSpan confirmationLifetime) =>
        Math.Max(1, (int)Math.Ceiling(confirmationLifetime.TotalDays));

    // A value saved before the minimum was raised is treated as the minimum.
    public static int ClampDays(int saved, TimeSpan confirmationLifetime) =>
        Math.Max(saved, MinDays(confirmationLifetime));

    public static UnconfirmedSignupDaysResult ValidateDays(string? input, TimeSpan confirmationLifetime)
    {
        var minDays = MinDays(confirmationLifetime);
        var outOfRange = $"The number of days must be between {minDays} and {MaxDays}";

        if (string.IsNullOrWhiteSpace(input))
            return new(null, "Enter the number of days to wait");

        if (!long.TryParse(input.Trim(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var days))
        {
            // A leading minus sign is a whole number that is out of range, not a typo.
            return long.TryParse(input.Trim(), System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture, out _)
                ? new(null, outOfRange)
                : new(null, "The number of days must be a whole number");
        }

        return days < minDays || days > MaxDays
            ? new(null, outOfRange)
            : new((int)days, null);
    }
}
