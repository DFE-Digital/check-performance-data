namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>What one gather of one cadence did.</summary>
public enum DigestGatherStatus
{
    /// <summary>A run for this period, or for a later one, exists already, so nothing was written.</summary>
    AlreadyDone,

    /// <summary>Changes are waiting, but no version of the summary template is live. Nothing was
    /// written and the items wait for the next pass.</summary>
    TemplateNotLive,

    /// <summary>The run was recorded. No change was waiting, so no summary was queued. This does not
    /// depend on the template.</summary>
    NoItems,

    /// <summary>The run was recorded and one summary send was queued.</summary>
    Queued,

    /// <summary>The gather of this cadence threw. Nothing was written for it, and the next pass tries
    /// again. The other cadence still runs.</summary>
    Failed
}

/// <param name="Cadence">Daily or Weekly.</param>
/// <param name="Status">What happened.</param>
/// <param name="SendId">The summary send, when one was queued.</param>
/// <param name="Recipients">How many addresses the summary send has a row for.</param>
/// <param name="Items">How many held changes the summary send now carries.</param>
/// <param name="Error">What the gather threw, when the status is <see cref="DigestGatherStatus.Failed"/>.</param>
public sealed record DigestGatherResult(
    string Cadence, DigestGatherStatus Status, Guid? SendId = null, int Recipients = 0, int Items = 0,
    Exception? Error = null);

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
}
