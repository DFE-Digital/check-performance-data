namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>
/// Thrown by an <see cref="INotifyDeliveryStatusClient"/> when a send has real (non-mocked) rows
/// but no key is currently available to poll GOV.UK Notify with. DeliveryStatusReconciler's own
/// broad catch around one send's reconciliation already leaves a send that threw due for the next
/// pass — this reuses that, rather than threading a new "unavailable" case through every caller,
/// and is finalised only by the existing 8-day retention rule if the key never comes back.
/// </summary>
public sealed class NotifyStatusUnavailableException() : Exception(
    "No GOV.UK Notify key is currently available to poll delivery status with.");
