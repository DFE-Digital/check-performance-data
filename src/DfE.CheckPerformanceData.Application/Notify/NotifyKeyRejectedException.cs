namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>
/// GOV.UK Notify refused the API key on a read: a 403 or an auth failure. Nothing can be read or
/// sent until somebody fixes the key, so a caller holds its work rather than failing it.
/// </summary>
public sealed class NotifyKeyRejectedException(Exception inner)
    : Exception("GOV.UK Notify refused the API key.", inner);
