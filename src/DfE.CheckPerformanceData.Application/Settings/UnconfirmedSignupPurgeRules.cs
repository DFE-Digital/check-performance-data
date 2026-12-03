namespace DfE.CheckPerformanceData.Application.Settings;

// The result of checking the number of days an admin typed.
public sealed record UnconfirmedSignupDaysResult(int? Days, string? Error)
{
    public bool IsValid => Error is null;
}

// Rules for the "days to wait before deleting" setting. The settings page and any other caller
// use the same check, so the limits live in one place.
public static class UnconfirmedSignupPurgeRules
{
    public const int MinDays = 1;
    public const int MaxDays = 365;

    public static UnconfirmedSignupDaysResult ValidateDays(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return new(null, "Enter the number of days to wait");

        if (!long.TryParse(input.Trim(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var days))
        {
            // A leading minus sign is a whole number that is out of range, not a typo.
            return long.TryParse(input.Trim(), System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture, out _)
                ? new(null, OutOfRange)
                : new(null, "The number of days must be a whole number");
        }

        return days is < MinDays or > MaxDays
            ? new(null, OutOfRange)
            : new((int)days, null);
    }

    private static string OutOfRange => $"The number of days must be between {MinDays} and {MaxDays}";
}
