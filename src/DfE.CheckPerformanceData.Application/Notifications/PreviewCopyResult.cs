namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// What happened to the "send me a copy" preview. <see cref="Mocked"/>: GOV.UK Notify is not
/// sending emails, so the preview went only to the application log.
/// </summary>
public enum PreviewCopyResult { Sent, NotSent, Suppressed, Mocked, RateLimited }
