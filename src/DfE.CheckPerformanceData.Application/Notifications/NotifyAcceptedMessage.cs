namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>An email that GOV.UK Notify accepted, as Notify reports it now.</summary>
public sealed record NotifyAcceptedMessage(string Id, string Status);
