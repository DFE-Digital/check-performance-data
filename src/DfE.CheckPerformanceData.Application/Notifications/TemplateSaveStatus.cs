namespace DfE.CheckPerformanceData.Application.Notifications;

public enum TemplateSaveStatus
{
    Saved,

    /// <summary>Another editor saved the draft after the page was opened. Nothing was saved.</summary>
    Stale,

    /// <summary>The template does not exist or is archived. Nothing was saved.</summary>
    NotFound
}
