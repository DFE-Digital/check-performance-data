namespace DfE.CheckPerformanceData.Application.Queue;

/// <summary>Works out when the retention job deletes dead-lettered messages.</summary>
public static class DeadLetterRetention
{
    /// <summary>When the oldest message is due to be deleted, or <c>null</c> when there is no message or the retention never deletes one.</summary>
    public static DateTime? NextDeletionUtc(IEnumerable<DateTime> deadLetteredAtUtc, int retentionDays)
    {
        if (retentionDays <= 0)
            return null;

        DateTime? oldest = deadLetteredAtUtc.Select(d => (DateTime?)d).Min();
        if (oldest is null || retentionDays > (DateTime.MaxValue - oldest.Value).TotalDays)
            return null;

        return oldest.Value.AddDays(retentionDays);
    }
}
