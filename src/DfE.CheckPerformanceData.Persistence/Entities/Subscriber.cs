namespace DfE.CheckPerformanceData.Persistence.Entities;

// A person who has asked to be emailed about something. The service's first per-person row:
// OrganisationLogin records that an organisation signed in, not who anybody is.
//
// A subscriber exists in one of two identity spaces, which is why UserSub is nullable:
//  - UserSub set    — someone signed in with DfE Sign-in. Their address came from the identity
//                     provider, so it needs no confirming.
//  - UserSub null   — someone typed an address into a mailing-list form without signing in. Their
//                     address is unproven until they click the link we email them, which is what
//                     ConfirmedAtUtc records.
//
// Page watching is only ever offered to signed-in people (an open "email this stranger whenever
// this page changes" endpoint is an abuse primitive, and page paths are enumerable from the
// sitemap). Mailing lists are open to both, because a list is a recruitment surface whose whole
// purpose is reach. The database enforces that asymmetry — see PageSubscriptionConfiguration.
public sealed class Subscriber
{
    public Guid Id { get; set; }

    // The DfE Sign-in subject claim, when this person arrived signed in. Null for an address typed
    // into a mailing-list form. Unique among non-null values.
    public string? UserSub { get; set; }

    // Lower-cased, trimmed address — the form every lookup and every duplicate check uses. Unique
    // among rows with a null UserSub; deliberately NOT globally unique, because DfE Sign-in permits
    // two accounts to share an address and a global constraint would turn that into a failed login
    // rather than the harmless duplicate it is. Send-time de-duplication is the backstop.
    public string EmailNormalised { get; set; } = string.Empty;

    // Name for greeting an email, when the identity provider gave us one. Never used for matching.
    public string? DisplayName { get; set; }

    // "SignedIn" or "Anonymous" — how this row first came to exist. Kept after a later merge
    // because it is the honest answer to "did this person ever prove this address by clicking a
    // link, or did an identity provider assert it?".
    public string Origin { get; set; } = string.Empty;

    // When the address became usable. Set immediately for a signed-in subscriber; set on the
    // double-opt-in click for an anonymous one. Null means "do not email this row".
    public DateTime? ConfirmedAtUtc { get; set; }

    // "Immediate", "Daily" or "Weekly" (Application.Notifications.DigestCadence). Stored as the
    // name so a new cadence does not renumber the existing rows.
    public string DigestCadence { get; set; } = Application.Notifications.DigestCadence.Immediate;

    // Set when this address must not be emailed again — a hard bounce, a spam complaint, or a
    // manual suppression. Checked before every send, ahead of any subscription.
    public DateTime? SuppressedAtUtc { get; set; }
    public string? SuppressionReason { get; set; }

    // When an admin last lifted a suppression on this address. The boundary the consecutive-
    // temporary-failure rule uses: a fresh run of three has to start after this moment, so an
    // address an admin just vouched for cannot be re-suppressed by evidence collected before the
    // lift.
    public DateTime? SuppressionClearedAtUtc { get; set; }

    // Organisation snapshot from the last sign-in, for segmenting a mailing list export. A
    // snapshot rather than a join: it is what was true when they subscribed, and the subscriber
    // may have no live login at all.
    public string? OrganisationName { get; set; }
    public string? Ukprn { get; set; }

    // Same snapshot idea as OrganisationName/Ukprn above, added to answer the two segmentation
    // questions a name alone cannot: which establishment (URN) and which local authority (the
    // first digits of the LAESTAB). Stored digits-only so a filter can match on a LA prefix.
    public string? OrganisationUrn { get; set; }
    public string? OrganisationLaestab { get; set; }
    public string? OrganisationTypeId { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    // Refreshed at each sign-in. Lets an "are these addresses still live?" question be answered
    // without emailing anybody.
    public DateTime? LastSeenAtUtc { get; set; }

    public ICollection<PageSubscription> PageSubscriptions { get; set; } = [];
    public ICollection<ListSubscription> ListSubscriptions { get; set; } = [];
    public ICollection<SubscriberToken> Tokens { get; set; } = [];
}
