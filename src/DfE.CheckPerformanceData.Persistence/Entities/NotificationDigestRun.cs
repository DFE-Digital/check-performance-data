namespace DfE.CheckPerformanceData.Persistence.Entities;

// One gather of one cadence for one London date. The unique index on cadence and period date is
// what makes the gather run once, however many passes or replicas try it.
public sealed class NotificationDigestRun
{
    public Guid Id { get; set; }

    /// <summary>Daily or Weekly.</summary>
    public string Cadence { get; set; } = "";

    /// <summary>The London date of the due time this run covers.</summary>
    public DateOnly PeriodDate { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    /// <summary>The summary send this run queued. Null when there was nothing to send.</summary>
    public Guid? NotificationSendId { get; set; }
}
