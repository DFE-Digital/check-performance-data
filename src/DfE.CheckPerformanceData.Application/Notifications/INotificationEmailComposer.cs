namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Builds the email for one send kind. The outbox drain does the work that every kind shares:
/// the suppression check, the claim renewal, the send and the handling of the outcome. A composer
/// does the one step that differs by kind: what to skip, which links to mint and which words to
/// fill in. Register one composer for each send kind.
/// </summary>
public interface INotificationEmailComposer
{
    /// <summary>The send kind this composer handles, as stored on the send.</summary>
    string Kind { get; }

    /// <summary>
    /// Builds the email for the recipient. It makes no change before it calls
    /// <see cref="EmailComposeContext.RenewClaimAsync"/>, and it mints every link through the
    /// context so that the drain can revoke the links of an email that was not sent.
    /// </summary>
    Task<ComposedEmail> ComposeAsync(
        ClaimedRecipient recipient, EmailComposeContext context, CancellationToken cancellationToken);
}

/// <summary>What a composer needs from the drain.</summary>
public sealed class EmailComposeContext
{
    private readonly ISubscriberTokenService _tokens;
    private readonly Func<CancellationToken, Task<bool>> _renewClaim;
    private readonly List<string> _minted = [];

    public EmailComposeContext(ISubscriberTokenService tokens, Func<CancellationToken, Task<bool>> renewClaim)
    {
        _tokens = tokens;
        _renewClaim = renewClaim;
    }

    /// <summary>The links minted so far, in order.</summary>
    public IReadOnlyList<string> MintedTokens => _minted;

    /// <summary>
    /// Extends the lease on the row. False means that another worker took the row back, and the
    /// composer returns <see cref="ComposedEmail.TakenBack"/>.
    /// </summary>
    public Task<bool> RenewClaimAsync(CancellationToken cancellationToken) => _renewClaim(cancellationToken);

    /// <summary>Mints a token for the subscriber and records it for the drain.</summary>
    public async Task<string> MintAsync(
        Guid subscriberId, SubscriberTokenScope scope, Guid? pageNodeId = null,
        Guid? mailingListId = null, CancellationToken cancellationToken = default)
    {
        var token = await _tokens.MintAsync(
            subscriberId, scope, pageNodeId, mailingListId, cancellationToken: cancellationToken);
        _minted.Add(token);
        return token;
    }
}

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
