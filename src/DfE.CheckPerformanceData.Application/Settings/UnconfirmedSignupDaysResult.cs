namespace DfE.CheckPerformanceData.Application.Settings;

// The result of checking the number of days an admin typed.
public sealed record UnconfirmedSignupDaysResult(int? Days, string? Error)
{
    public bool IsValid => Error is null;
}
