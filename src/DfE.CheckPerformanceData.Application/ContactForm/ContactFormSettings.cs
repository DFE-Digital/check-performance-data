namespace DfE.CheckPerformanceData.Application.ContactForm;

/// <summary>
/// Configuration for the Contact us form. The Zendesk ids are different in each Zendesk
/// instance, so they live here and not in code.
/// </summary>
public sealed class ContactFormSettings
{
    public const string SectionName = "ContactForm";

    /// <summary>The name of the rate limit policy on the form's POST action.</summary>
    public const string RateLimitPolicy = "contact-form";

    public long? BrandId { get; set; }

    public long? TicketFormId { get; set; }

    /// <summary>Zendesk ticket field ids, by the <c>zendeskField</c> keys in the form definition.</summary>
    public Dictionary<string, long> ZendeskFieldIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public int MaxFiles { get; set; } = 5;

    public long MaxFileBytes { get; set; } = 10 * 1024 * 1024;

    // An array, not a list: configuration binding replaces an array, but adds to a list.
    public string[] AllowedExtensions { get; set; } = [".csv", ".jpeg", ".jpg", ".pdf", ".png", ".xls", ".xlsx"];

    /// <summary>The number of submissions that one client IP address can send in one window.</summary>
    public int RateLimitPermits { get; set; } = 5;

    public int RateLimitWindowMinutes { get; set; } = 10;
}
