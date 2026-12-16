namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The codes stored for each kind of template history entry.</summary>
public static class EmailTemplateEventActions
{
    public const string Created = "Created";
    public const string NameChanged = "NameChanged";
    public const string DescriptionChanged = "DescriptionChanged";
    public const string VersionPublished = "VersionPublished";
    public const string VersionScheduled = "VersionScheduled";
    public const string VersionUnscheduled = "VersionUnscheduled";
    public const string VersionDeleted = "VersionDeleted";
    public const string Archived = "Archived";
    public const string Restored = "Restored";

    /// <summary>The sentence shown in the history table for one stored entry.</summary>
    public static string Describe(string action, string? detail) => action switch
    {
        Created => "Created",
        NameChanged => $"Name changed {detail}".TrimEnd(),
        DescriptionChanged => "Description changed",
        VersionPublished => $"Version {detail} published",
        VersionScheduled => $"Version {detail} scheduled",
        VersionUnscheduled => $"Version {detail} unscheduled",
        VersionDeleted => $"Version {detail} deleted",
        Archived => "Archived",
        Restored => "Restored",
        _ => action
    };
}
