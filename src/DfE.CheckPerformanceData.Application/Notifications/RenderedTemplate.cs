namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// A template rendered for one recipient: subject and body with placeholders filled. A URL
/// placeholder that failed the link guard is dropped from <see cref="RejectedLinks"/> rather than
/// inserted — see <see cref="IsSendable"/>.
/// </summary>
public sealed record RenderedTemplate
{
    public required string Subject { get; init; }
    public required string Body { get; init; }
    public IReadOnlyList<string> RejectedLinks { get; init; } = [];

    /// <summary>False when at least one URL placeholder was rejected and must not be sent as-is.</summary>
    public bool IsSendable => RejectedLinks.Count == 0;

    // The subject and body can hold token links, so the generated ToString shows them masked.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Subject = ").Append(EmailLinkRedaction.Redact(Subject))
            .Append(", Body = ").Append(EmailLinkRedaction.Redact(Body))
            .Append(", RejectedLinks = ").Append(RejectedLinks.Count);
        return true;
    }
}
