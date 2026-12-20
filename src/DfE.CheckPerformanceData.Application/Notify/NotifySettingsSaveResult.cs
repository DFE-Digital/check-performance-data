namespace DfE.CheckPerformanceData.Application.Notify;

public sealed record NotifySettingsSaveResult(NotifySettingsSaveOutcome Outcome, int NewVersion)
{
    public bool ConcurrencyConflict => Outcome == NotifySettingsSaveOutcome.ConcurrencyConflict;

    public static NotifySettingsSaveResult Saved(int newVersion) => new(NotifySettingsSaveOutcome.Saved, newVersion);
    public static NotifySettingsSaveResult Conflict(int currentVersion) =>
        new(NotifySettingsSaveOutcome.ConcurrencyConflict, currentVersion);
}
