namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>Whether the admin-entered API key is usable, as far as the resolver is concerned —
/// built from whatever NotifyRuntime found when it tried to read and decrypt the stored value.</summary>
public enum AdminKeyState { None, Readable, Unreadable }
