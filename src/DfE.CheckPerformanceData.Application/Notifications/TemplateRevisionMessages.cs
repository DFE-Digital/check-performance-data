namespace DfE.CheckPerformanceData.Application.Notifications;

public static class TemplateRevisionMessages
{
    /// <summary>Shown on the edit page when a save or a publish comes from a stale page.</summary>
    public const string StaleSave =
        "Someone else saved this email after you opened it. Copy your changes, reload the page and make them again";

    /// <summary>Shown when another editor saved or published the draft between this editor's save
    /// and this editor's publish.</summary>
    public const string ChangedWhilePublishing =
        "Someone else changed this email while you were publishing it. Check the words and publish again";

    /// <summary>True for the errors that mean another editor's words are now in the draft.</summary>
    public static bool IsAboutAnotherEditor(TemplateValidationError error) =>
        error.Message is StaleSave or ChangedWhilePublishing;
}
