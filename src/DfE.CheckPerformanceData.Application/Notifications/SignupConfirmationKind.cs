namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Which confirmation email a sign-up needs.</summary>
public enum SignupConfirmationKind
{
    /// <summary>A link that joins a mailing list.</summary>
    List,

    /// <summary>A link that follows a content page.</summary>
    Page
}
