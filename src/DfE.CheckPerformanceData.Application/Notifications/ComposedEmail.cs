namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The result of composing one email: a skip, a lost claim, or the words to send.</summary>
public sealed record ComposedEmail
{
    private ComposedEmail() { }

    /// <summary>Set when the row is skipped with this reason, and nothing is sent.</summary>
    public string? SkipReason { get; private init; }

    /// <summary>
    /// Set when the email must not go out and a retry would fail the same way. The row is failed
    /// with this text and nothing is sent.
    /// </summary>
    public string? Refusal { get; private init; }

    /// <summary>True when another worker took the row back. This worker sends nothing.</summary>
    public bool IsTakenBack { get; private init; }

    public Guid? TemplateVersionId { get; private init; }
    public IReadOnlyDictionary<string, string?>? Values { get; private init; }

    /// <summary>The one-click unsubscribe link of the email, for the message header.</summary>
    public string? UnsubscribeUrl { get; private init; }

    public static ComposedEmail Skip(string reason) => new() { SkipReason = reason };

    public static ComposedEmail Refuse(string error) => new() { Refusal = error };

    public static ComposedEmail TakenBack { get; } = new() { IsTakenBack = true };

    public static ComposedEmail Ready(
        Guid templateVersionId, IReadOnlyDictionary<string, string?> values, string? unsubscribeUrl) =>
        new() { TemplateVersionId = templateVersionId, Values = values, UnsubscribeUrl = unsubscribeUrl };
}
