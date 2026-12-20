namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// What a valid unsubscribe token points at, resolved for the confirmation page. Carries no email
/// address: the page is reachable by anyone holding the link, so it must not confirm who the
/// subscriber is.
/// </summary>
public sealed record UnsubscribeTarget
{
    public required SubscriberTokenScope Scope { get; init; }

    /// <summary>What the person will stop hearing about, phrased for a confirmation page.</summary>
    public required string Description { get; init; }

    /// <summary>
    /// True when the token has already been used. The action still succeeds — a mail client may fire
    /// the List-Unsubscribe request more than once, and the second attempt must report success
    /// rather than "no longer valid" — but the page can say it was already done.
    /// </summary>
    public bool AlreadyUnsubscribed { get; init; }
}
