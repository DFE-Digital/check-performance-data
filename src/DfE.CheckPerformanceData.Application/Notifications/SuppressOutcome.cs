namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What a manual turn-off attempt did.</summary>
public enum SuppressOutcome
{
    /// <summary>Every row on the address is now suppressed.</summary>
    Suppressed,

    /// <summary>The subscriber is unknown, or the address was already suppressed for some reason.</summary>
    NothingToDo,

    /// <summary>The row's address is no longer the one the operator was shown; nothing was written.
    /// The operator must review the current address and confirm again.</summary>
    AddressChanged
}
