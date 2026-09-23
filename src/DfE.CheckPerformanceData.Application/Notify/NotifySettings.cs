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
    /// here and be injected at send time.
    /// </summary>
    public string GenericTemplateId { get; set; } = null!;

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