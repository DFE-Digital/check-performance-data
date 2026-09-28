using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Web.ViewComponents;

/// <summary>One reason's exact GDS copy: a heading sentence, a body sentence, and — for
/// every reason but NoLinkBase, which has nothing to click — a change link gated to holders of
/// notification-settings.</summary>
public sealed record NotifyStatusReasonCopy(string Heading, string Body, string? LinkText, string? LinkHref);

/// <summary>The exact GDS copy table, keyed by <see cref="NotifyMockReason"/>. Kept
/// as plain data rather than inline in the Razor view so it can be read straight off, and so a
/// future reason enum member fails a lookup loudly instead of rendering blank.</summary>
public static class NotifyStatusReasonCopyTable
{
    public static readonly IReadOnlyDictionary<NotifyMockReason, NotifyStatusReasonCopy> Entries =
        new Dictionary<NotifyMockReason, NotifyStatusReasonCopy>
        {
            [NotifyMockReason.NoKey] = new(
                "There is no GOV.UK Notify API key",
                "The system works, but no emails will be sent.",
                "Add an API key", "/admin/notifications/settings/api-key"),
            [NotifyMockReason.SendingOff] = new(
                "Emails are not currently being sent by the system",
                "Sign-up confirmations and test emails are written to the application log instead. " +
                "Page-change emails wait in the queue until sending is turned on.",
                "Change email sending", "/admin/notifications/settings/sending"),
            [NotifyMockReason.KeyUnreadable] = new(
                "The stored GOV.UK Notify API key cannot be read",
                "No emails will be sent until the key is entered again.",
                "Enter the API key again", "/admin/notifications/settings/api-key"),
            [NotifyMockReason.NoTemplate] = new(
                "There is no GOV.UK Notify email template ID",
                "No emails will be sent until the template ID is added.",
                "Add the template ID", "/admin/notifications/settings/ids"),
            [NotifyMockReason.NoLinkBase] = new(
                "Links in emails cannot be built",
                "No emails will be sent until this environment's Notify:LinkBaseUrl is set to a " +
                "full web address. Ask the team that runs the service.",
                null, null)
        };
}
