namespace DfE.CheckPerformanceData.Application.Notifications;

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

    /// <summary>The "manage" link of a signed-in person: the settings page they can open.</summary>
    public const string SignedInManagePath = "/notifications";

    /// <summary>
    /// Mints the two links every email to a subscriber carries. The unsubscribe link is minted
    /// first, with the scope and the page or list given. A person who is not signed in cannot open
    /// the settings page, so their "manage" link opens a preferences page of their own.
    /// </summary>
    public async Task<RecipientLinks> MintLinksAsync(
        ClaimedRecipient recipient, SubscriberTokenScope unsubscribeScope, Guid? pageNodeId = null,
        Guid? mailingListId = null, CancellationToken cancellationToken = default)
    {
        var unsubscribe = await MintAsync(
            recipient.SubscriberId, unsubscribeScope, pageNodeId, mailingListId, cancellationToken);
        string? preferences = null;
        if (!recipient.SignedIn)
        {
            preferences = EmailLinkRedaction.PreferencesPath(await MintAsync(
                recipient.SubscriberId, SubscriberTokenScope.ManagePreferences, cancellationToken: cancellationToken));
        }

        return new RecipientLinks(EmailLinkRedaction.UnsubscribePath(unsubscribe), preferences);
    }
}
