namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// An admin saved a row that somebody else changed after the form was loaded. The service refuses
/// the save and changes nothing. A form shows <see cref="AdminConcurrency.Message"/>.
/// </summary>
public sealed class ConcurrencyConflictException() : Exception(AdminConcurrency.Message);

public static class AdminConcurrency
{
    public const string Message =
        "Somebody else changed this while you were editing. Check the current values and try again.";
}
