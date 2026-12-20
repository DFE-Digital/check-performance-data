namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The links of one email, as paths on this service.</summary>
/// <param name="UnsubscribePath">The one-click unsubscribe link.</param>
/// <param name="PreferencesPath">The preferences page link. Null for a signed-in person.</param>
public sealed record RecipientLinks(string UnsubscribePath, string? PreferencesPath)
{
    /// <summary>The "manage" link: the preferences page, or the settings page when signed in.</summary>
    public string ManagePath => PreferencesPath ?? EmailComposeContext.SignedInManagePath;

    // The paths carry tokens that act for the subscriber, so the generated ToString (which would
    // print them) shows them masked.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("UnsubscribePath = ").Append(EmailLinkRedaction.Redact(UnsubscribePath))
            .Append(", PreferencesPath = ").Append(EmailLinkRedaction.Redact(PreferencesPath));
        return true;
    }
}
