namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Turns the page changes held for people who chose a daily or weekly summary into one summary send
/// per cadence. It only queues rows. The outbox drain sends them.
/// </summary>
public interface INotificationDigestGatherer
{
    /// <summary>Gathers both cadences, each for the period that is due now. A failure of one cadence
    /// is returned as <see cref="DigestGatherStatus.Failed"/> and does not stop the other.</summary>
    Task<IReadOnlyList<DigestGatherResult>> RunAsync(CancellationToken cancellationToken = default);

    /// <summary>Gathers one cadence (<see cref="DigestCadence.Daily"/> or <see cref="DigestCadence.Weekly"/>).</summary>
    Task<DigestGatherResult> RunCadenceAsync(string cadence, CancellationToken cancellationToken = default);

    /// <summary>Gathers one cadence for the period that is due now, even when a run is already
    /// recorded for that period: the run is forgotten and the gather runs again, in one
    /// transaction. Other periods and the other cadence keep their runs. For development tools only.</summary>
    Task<DigestGatherResult> RunCadenceAgainAsync(string cadence, CancellationToken cancellationToken = default);
}
