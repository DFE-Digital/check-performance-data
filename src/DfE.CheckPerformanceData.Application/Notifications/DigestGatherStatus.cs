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
