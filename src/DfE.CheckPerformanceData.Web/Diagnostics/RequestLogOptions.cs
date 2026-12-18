using System.ComponentModel.DataAnnotations;
using Serilog.Events;

namespace DfE.CheckPerformanceData.Web.Diagnostics;

public sealed class RequestLogOptions : IValidatableObject
{
    public const string SectionName = "RequestLog";

    /// <summary>
    /// Path prefixes whose successful requests are logged at <see cref="QuietLevel"/>. Each starts
    /// with <c>/</c> and matches whole path segments, ignoring case. Configuration adds to this
    /// list. It cannot remove a default.
    /// </summary>
    public List<string> QuietPathPrefixes { get; set; } =
    [
        HealthCheckEndpoint.Path,
        "/css",
        "/js",
        "/lib",
        "/images",
        "/assets",
        "/favicon.ico",
        "/govuk-frontend.min.css",
        "/govuk-frontend.min.js",
        "/cms/custom.css",
        "/cms/custom.js",
    ];

    /// <summary>
    /// The level for a successful request to a quiet path. The minimum level is Information, so
    /// Verbose entries are written nowhere. Set it to Information to log them again.
    /// </summary>
    public LogEventLevel QuietLevel { get; set; } = LogEventLevel.Verbose;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var prefix in QuietPathPrefixes)
        {
            if (string.IsNullOrWhiteSpace(prefix) || !prefix.StartsWith('/'))
            {
                yield return new ValidationResult(
                    $"Each {nameof(QuietPathPrefixes)} entry must start with '/'.",
                    [nameof(QuietPathPrefixes)]);
                yield break;
            }
        }
    }
}
