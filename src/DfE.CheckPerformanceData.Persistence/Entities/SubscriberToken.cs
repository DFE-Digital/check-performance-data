namespace DfE.CheckPerformanceData.Persistence.Entities;

// An opaque capability handed to a subscriber in an email: unsubscribe from one thing, unsubscribe
// from everything, confirm an address, or open the preferences page without signing in.
//
// A table rather than a column on Subscriber, for two reasons. A one-click unsubscribe link has to
// name what it unsubscribes from, so there are as many live tokens as there are things followed.
// And when two subscriber rows merge, the tokens already sitting in people's inboxes have to be
// re-pointed at the surviving row — a dead List-Unsubscribe link is exactly what GOV.UK Notify's
// terms permit them to stop a service for, so revoking them is not an option.
//
// Storage mirrors ShareToken: 32 random bytes, base64url in the URL, only the SHA-256 hash here, so
// a database read can never reveal a live token.
public sealed class SubscriberToken
{
    public Guid Id { get; set; }

    public Guid SubscriberId { get; set; }
    public Subscriber Subscriber { get; set; } = null!;

    // The address the link was sent to: the subscriber's address when the token was minted. An
    // unsubscribe acts on this address, not on the row's current one, so after an address move an
    // old mailbox's link cannot stop mail at the new address. Erasing the address removes the token.
    public string EmailNormalised { get; set; } = string.Empty;

    // SHA-256 of the opaque token. The token itself is never persisted.
    public string TokenHash { get; set; } = string.Empty;

    // What the token authorises: "UnsubscribePage", "UnsubscribeList", "UnsubscribeAll",
    // "ConfirmAddress" or "ManagePreferences". Stored as the name so a new scope does not renumber
    // existing rows, and checked on use so a token cannot be replayed against a different surface.
    public string Scope { get; set; } = string.Empty;

    // The single page or list the token is scoped to, when its scope is one of the targeted ones.
    public Guid? PageNodeId { get; set; }
    public Guid? MailingListId { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    // When the email that holds this link went. Set for a confirm link and for the unsubscribe link of
    // a page-follow welcome email. A confirm link: null while the email waits in the queue, and for
    // ever if it was lost; a repeat sign-up keeps a link only once its email went, or while the email
    // can still be in the queue (OpenSignupService.UnsentLinkGrace). A welcome link: a second welcome
    // for the same page within 24 hours of this time is not sent (PageFollowWelcomeService).
    public DateTime? EmailedAtUtc { get; set; }

    // When the send of the email that holds a confirm link failed or threw. The link stays working:
    // a timed-out send can still have reached the inbox, and an admin can resend the email from the
    // log. A repeat sign-up does not keep a link marked here, so it sends a fresh one.
    public DateTime? EmailFailedAtUtc { get; set; }

    // Confirmation tokens are single-use. Unsubscribe tokens are not: a mail client may fire the
    // List-Unsubscribe request more than once, and the second attempt must still report success
    // rather than "no longer valid".
    public DateTime? UsedAtUtc { get; set; }

    // Set when the token stops working ahead of its natural life — the subscription it pointed at
    // is gone, or the address was suppressed.
    public DateTime? RevokedAtUtc { get; set; }

    // When the token stops working. A confirm link lives for days. A link in a sent email (unsubscribe
    // or preferences) lives for the configured number of months. A daily job deletes expired rows.
    public DateTime? ExpiresAtUtc { get; set; }

    // Names typed on an open (anonymous) sign-up form ride here, not on the subscriber row, until
    // the confirmation link is clicked — only used by a ConfirmAddress-scoped token. The link lands
    // on a page that shows these back for review; ConfirmAsync stores whatever the confirmation
    // form submits, not necessarily what is parked here, and clears this row's copy in the same
    // save either way, so a stranger's typed name never lands on a membership unseen.
    public string? PendingFirstName { get; set; }
    public string? PendingLastName { get; set; }

    // The page a list sign-up form was on, parked the same way. Stored on the membership when the
    // link is used, then cleared with the names. Not a foreign key: a page may be soft-deleted.
    public Guid? PendingSourcePageNodeId { get; set; }
}
