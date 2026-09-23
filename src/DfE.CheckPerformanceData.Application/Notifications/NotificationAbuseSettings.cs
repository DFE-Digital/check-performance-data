namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Limits on the endpoints that make this service send mail to an address supplied in a request.
///
/// Open list signup and template test sends are the only two places where an HTTP request causes an
/// email to somewhere the caller chose. Without a ceiling each is a way to have a gov.uk domain
/// deliver unwanted mail to a third party, and to burn the service's Notify daily allowance.
///
/// Configurable rather than constant so a limit can be tightened in an incident without a
/// deployment, and so the numbers are an operational decision rather than a code review.
/// </summary>
public sealed class NotificationAbuseSettings
{
    public const string SectionName = "NotificationAbuse";

    /// <summary>How many signup requests one address may cause in the rolling window.</summary>
    public int SignupsPerAddressPerWindow { get; set; } = 3;

    /// <summary>How many signup requests one client address may make in the rolling window.</summary>
    public int SignupsPerClientPerWindow { get; set; } = 10;

    /// <summary>The rolling window both signup limits apply over.</summary>
    public TimeSpan SignupWindow { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// How long a confirmation link stays usable. Long enough to survive a weekend, short enough
    /// that an unconfirmed row is not an indefinite record of an address somebody never confirmed.
    /// </summary>
    public TimeSpan ConfirmationLifetime { get; set; } = TimeSpan.FromDays(7);

    /// <summary>How many test sends one administrator may trigger in the rolling window.</summary>
    public int TestSendsPerUserPerWindow { get; set; } = 20;

    /// <summary>The rolling window the test-send limit applies over.</summary>
    public TimeSpan TestSendWindow { get; set; } = TimeSpan.FromHours(1);
}
