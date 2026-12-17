namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// An email that GOV.UK Notify accepted, as Notify reports it now. <paramref name="Body"/> is the
/// text Notify holds for the email, when it gives it. It can hold live links: never log it.
/// </summary>
public sealed record NotifyAcceptedMessage(string Id, string Status, string? Body = null);
