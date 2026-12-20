using System.Globalization;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Extensions;

namespace DfE.CheckPerformanceData.Web.Models.EmailTemplates;

/// <summary>
/// The GDS-style copy for every way a test send can fail, kept out of the view so it stays
/// unit-testable and the view stays logic-free.
/// </summary>
public static class TemplateTestSendMessages
{
    /// <summary>Shown when a test is aimed at a suppressed address. Nothing was sent.</summary>
    public const string SuppressedText =
        "This address is blocked because earlier emails to it bounced or an administrator blocked it. Nothing was sent. Use a different address.";

    public static TemplateValidationError? For(TemplateTestSendResult result, string field) =>
        result.Status switch
        {
            TemplateTestSendStatus.RateLimited => new TemplateValidationError(field, RateLimited(result)),
            TemplateTestSendStatus.NotOnGuestList => new TemplateValidationError(
                field, "This environment's GOV.UK Notify service is in trial mode, so it can only send to its team members and guest list. Ask for this address to be added to the guest list, or send the test to yourself."),
            TemplateTestSendStatus.Suppressed => new TemplateValidationError(field, SuppressedText),
            TemplateTestSendStatus.SendFailed => new TemplateValidationError(
                field, "The test email could not be sent. Try again later."),
            TemplateTestSendStatus.LinkRejected => new TemplateValidationError(
                field, "This email's links do not point at this service, so a test cannot be sent. Check the service's link address setting."),
            TemplateTestSendStatus.InvalidAddress => new TemplateValidationError(
                field, "Enter an email address in the correct format, like name@example.com"),
            TemplateTestSendStatus.NoOwnAddress => new TemplateValidationError(
                field, "Your account has no email address, so a test cannot be sent to you."),
            TemplateTestSendStatus.NoSuchVersion => new TemplateValidationError(field, "This version no longer exists."),
            TemplateTestSendStatus.NoIdentity => new TemplateValidationError(field, "You must be signed in to send a test."),
            _ => null
        };

    /// <summary>Blank field: nothing was typed. A distinct message from a syntactically invalid one.</summary>
    public static TemplateValidationError EnterAnAddress(string field) =>
        new(field, "Enter an email address");

    private static string RateLimited(TemplateTestSendResult result)
    {
        var resetsAtUtc = result.ResetsAtUtc ?? result.RefusedAtUtc ?? DateTime.UtcNow;
        var resetLondon = LondonTime.ToLondon(resetsAtUtc);
        // Compared with the moment the service refused the send, not the clock now, so the copy
        // does not depend on when the page renders. Without a refusal time, show the full date.
        var sameLondonDay = result.RefusedAtUtc is { } refusedAtUtc
                            && resetLondon.Date == LondonTime.ToLondon(refusedAtUtc).Date;
        var time = resetLondon.ToString("h:mmtt", CultureInfo.InvariantCulture).ToLowerInvariant();
        var when = sameLondonDay ? $"after {time}" : $"after {time} on {resetLondon:d MMMM yyyy}";

        return result.Limit switch
        {
            TemplateTestLimit.UserHour =>
                $"You have sent {result.LimitValue} test emails in the last hour, which is the most allowed. You can send another {when}.",
            TemplateTestLimit.UserDay =>
                $"You have sent {result.LimitValue} test emails in the last 24 hours, which is the most allowed. You can send another {when}.",
            TemplateTestLimit.Address =>
                $"This address has already been sent {result.LimitValue} test emails in the last 24 hours, which is the most allowed. You can send it another test {when}.",
            TemplateTestLimit.Environment =>
                $"This environment has sent {result.LimitValue} test emails in the last 24 hours, which is the most allowed across all administrators. Tests can be sent again {when}.",
            _ => "You have reached a sending limit for test emails. Try again later."
        };
    }
}
