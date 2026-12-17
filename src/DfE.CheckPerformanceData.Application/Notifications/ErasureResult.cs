namespace DfE.CheckPerformanceData.Application.Notifications;

public enum ErasureResult
{
    NotFound,
    Erased,

    /// <summary>The address on the row is no longer the one the operator was shown, so nothing was
    /// erased. The operator must review the new address and confirm again.</summary>
    AddressChanged
}
