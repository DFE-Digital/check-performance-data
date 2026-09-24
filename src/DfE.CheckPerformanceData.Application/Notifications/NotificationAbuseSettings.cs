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

    /// <summary>How many signup requests one address may cause in the fixed window.</summary>
    public int SignupsPerAddressPerWindow { get; set; } = 3;

    /// <summary>How many signup requests one client address may make in the fixed window.</summary>
    public int SignupsPerClientPerWindow { get; set; } = 10;

    /// <summary>The fixed window both signup limits apply over — it opens at the first request and
    /// resets once it has elapsed, rather than continuously sliding.</summary>
    public TimeSpan SignupWindow { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// How long a confirmation link stays usable. Long enough to survive a weekend, short enough
    /// that an unconfirmed row is not an indefinite record of an address somebody never confirmed.
    /// </summary>
    public TimeSpan ConfirmationLifetime { get; set; } = TimeSpan.FromDays(7);

    /// <summary>How many test sends one administrator may trigger in the fixed hourly window.</summary>
    public int TestSendsPerUserPerWindow { get; set; } = 20;

    /// <summary>The fixed window the hourly test-send limit applies over — it opens at the first
    /// send and resets once it has elapsed, rather than continuously sliding.</summary>
    public TimeSpan TestSendWindow { get; set; } = TimeSpan.FromHours(1);

    /// <summary>How many test sends one administrator may trigger in the fixed 24-hour window.</summary>
    public int TestSendsPerUserPerDay { get; set; } = 60;

    /// <summary>
    /// How many test sends one typed destination address may receive in the fixed 24-hour window,
    /// regardless of which administrator sent them. Does not apply to "send to me".
    /// </summary>
    public int TestSendsPerAddressPerDay { get; set; } = 5;

    /// <summary>
    /// How many test sends this environment may send in total in the fixed 24-hour window, across
    /// every administrator. A shared ceiling on the environment's Notify allowance.
    /// </summary>
    public int TestSendsPerEnvironmentPerDay { get; set; } = 200;

    /// <summary>The fixed window the three 24-hour test-send limits apply over — it opens at the
    /// first send in each and resets once it has elapsed, rather than continuously sliding.</summary>
    public TimeSpan TestSendDayWindow { get; set; } = TimeSpan.FromHours(24);

    /// <summary>
    /// Keys the hash that stands in for a test-send recipient's address in the audit trail and in
    /// rate-limit keys. A secret: supplied through Key Vault in every deployed environment,
    /// including DEV — DEV runs with ASPNETCORE_ENVIRONMENT=Development, but the fallback key below
    /// only applies to a local development host that also sets Dev:ToolsEnabled (see
    /// NotificationHostEnvironment.AllowsDevelopmentHashKey), so DEV needs a real one like every
    /// other environment. When unset and no such local host is asking, sending a test to a typed
    /// address is refused rather than falling back to an unkeyed hash a dictionary of addresses
    /// could reverse.
    /// </summary>
    public string? RecipientHashKey { get; set; }
}
