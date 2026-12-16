namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>Same shape as <see cref="NotifyMode"/>, minus <see cref="NotifyMode.Live"/> — the
/// reason a mocked send or a held outbox row gives for not having gone out for real.</summary>
public enum NotifyMockReason { SendingOff, NoKey, KeyUnreadable, NoTemplate, NoLinkBase }
