namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What an unsuppress attempt did.</summary>
public enum UnsuppressOutcome
{
    /// <summary>Every suppressed row for the address is lifted.</summary>
    Lifted,

    /// <summary>The subscriber is unknown, or the address was not suppressed — nothing to do.</summary>
    NothingToLift,

    /// <summary>
    /// Refused: one of the address's rows is a bare "keep, never contact again" row left by an
    /// erasure request. Lifting it would undo that request without the person asking again, so
    /// nothing is written — the address has to be erased before it can be mailed again.
    /// </summary>
    RefusedBlocked,

    /// <summary>The row's address is no longer the one the operator was shown; nothing was
    /// written. The operator must review the current address and confirm again.</summary>
    AddressChanged
}
