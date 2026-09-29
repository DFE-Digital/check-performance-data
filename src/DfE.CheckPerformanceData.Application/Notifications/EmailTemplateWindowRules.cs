namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The dates a template version's publish window may take, shared by the service and the admin
/// controller so a crafted POST that skips the form is held to the same rule as someone using it.
/// </summary>
public static class EmailTemplateWindowRules
{
    /// <param name="fromUtc">The proposed start. When <paramref name="startIsNow"/> is true this is
    /// expected to already be "now" — the caller resolves that before calling in.</param>
    /// <param name="toUtc">The proposed end, or null to leave the version open-ended.</param>
    /// <param name="nowUtc">The service clock's current instant.</param>
    /// <param name="versionIsLive">Whether the version being scheduled is live right now.</param>
    /// <param name="existingFromUtc">The version's current start, used to refuse moving the start of
    /// a version that is already live — its words are already being sent from that moment.</param>
    /// <param name="startIsNow">True when the caller chose "start now" rather than a specific date.</param>
    public static IReadOnlyList<TemplateValidationError> Validate(
        DateTime fromUtc, DateTime? toUtc, DateTime nowUtc, bool versionIsLive, DateTime? existingFromUtc,
        bool startIsNow)
    {
        var errors = new List<TemplateValidationError>();

        if (versionIsLive)
        {
            // The version is already being sent from existingFromUtc. Letting its start move would
            // rewrite when an email that has already gone out is recorded as having started.
            if (existingFromUtc is null || fromUtc != existingFromUtc.Value)
            {
                errors.Add(new TemplateValidationError(
                    "StartAt", "You cannot change when the version in use now started"));
            }
        }
        else if (!startIsNow && fromUtc <= nowUtc)
        {
            errors.Add(new TemplateValidationError(
                "StartAt", "The start must be in the future. To start now, choose ‘Now’"));
        }

        if (toUtc is { } to)
        {
            if (to <= fromUtc)
            {
                errors.Add(new TemplateValidationError("EndAt", "The end must be after the start"));
            }
            else if (to <= nowUtc)
            {
                errors.Add(new TemplateValidationError("EndAt", "The end must be in the future"));
            }
        }

        return errors;
    }
}
