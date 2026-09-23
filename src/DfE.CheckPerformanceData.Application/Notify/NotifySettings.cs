using System.ComponentModel.DataAnnotations;

namespace DfE.CheckPerformanceData.Application.Notify;

public class NotifySettings
{
    public const string SectionName = "Notify";

    [Required]
    public string ApiKey { get; set; } = null!;


    public string PupilDataCheckConfirmTemplateId { get; set; } = null!;


    public string PupilDataCheckWithdrawTemplateId { get; set; } = null!;


    public string SubmissionNotificationTemplateId { get; set; } = null!;

    public string WithdrawNotificationTemplateId { get; set; } = null!;
    public string DlqThresholdTemplateId { get; set; } = null!;

    public string BulkSubmissionNotificationTemplateId { get; set; } = null!;

    /// <summary>
    /// AB#298309: confirms a submitted results enquiry (every enquiry type; template content in
    /// docs/results-enquiry.md, "Confirmation email"). Not <c>[Required]</c> — until the template
    /// exists an unset value must degrade to "no email sent, warning logged" rather than stopping
    /// the app from starting.
    /// </summary>
    public string ResultsEnquirySubmittedTemplateId { get; set; } = null!;

    /// <summary>
    /// The one thin Notify template that carries administrator-authored words. It declares exactly
    /// ((subject)) and ((body)); everything an administrator writes travels in those. Needed because
    /// Notify templates cannot be created or edited through its API, so the content has to live
    /// here and be injected at send time. Required and validated as a GUID on the real path — see
    /// <see cref="Infrastructure.DependencyManager.AddNotifyService"/> — because a missing or
    /// mistyped id means no administrator-authored email can ever be sent. Never validated on the
    /// fake path: the fake never talks to Notify, so it never needs a template id at all.
    /// </summary>
    [Required(ErrorMessage = "Notify:GenericEmailTemplateId must be the id of the GOV.UK Notify template that carries ((subject)) and ((body)).")]
    public string GenericEmailTemplateId { get; set; } = null!;

    /// <summary>
    /// The reply-to address configured on this environment's GOV.UK Notify service, used only by
    /// the module's own mail (<see cref="NotifySendOutcome"/> sends). Optional — blank means
    /// Notify's own default reply-to for the service applies. Per environment, because reply-to
    /// addresses belong to a Notify service, not to the application.
    /// </summary>
    public string? ReplyToId { get; set; }

    /// <summary>
    /// A human-readable label for the GOV.UK Notify service currently in use, shown on the
    /// notification admin surfaces so an operator can tell which service (and therefore which
    /// deliverability, rate limits and audit trail) is behind the emails they are looking at. Per
    /// environment; never validated — a missing label must not stop the app starting, it just falls
    /// back to a generic display value.
    /// </summary>
    public string? ServiceLabel { get; set; }

    /// <summary>
    /// Confirms an address typed into an open mailing-list signup form (the double opt-in link).
    /// Not <c>[Required]</c>: until the template exists an unset value must degrade to "no email
    /// sent, warning logged" rather than stopping the app from starting.
    /// </summary>
    public string ListSignupConfirmTemplateId { get; set; } = null!;

    /// <summary>
    /// Batch size at or above which a single consolidated submission email is sent instead of one
    /// email per request. Below it, individual emails are sent (parity with single submissions).
    /// </summary>
    public int BulkConsolidationThreshold { get; set; } = 5;


    public string? LinkBaseUrl { get; set; }

    public string? UtmSource { get; set; }

    public string? UtmMedium { get; set; }

    public Dictionary<string, string>? UtmCampaigns { get; set; }
}