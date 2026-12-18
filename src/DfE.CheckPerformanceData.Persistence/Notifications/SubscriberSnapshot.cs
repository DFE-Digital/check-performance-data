using DfE.CheckPerformanceData.Application.Dashboard;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Entities;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// The one rule for copying a signed-in person's claims onto their subscriber row. Sign-in and the
/// creation of a row from a follow or join use it, so the paths cannot store the same claims
/// differently; a later follow or join on an existing row only touches last-seen.
/// It does not write the address, the suppression or the confirmation: only sign-in changes those.
/// </summary>
internal static class SubscriberSnapshot
{
    public static void Apply(Subscriber subscriber, SubscriberIdentity identity, DateTime nowUtc)
    {
        // A missing name claim keeps the stored name. It is not a request to remove it. The name is
        // cleaned and cut to the column length (SubscriberDisplayName), not held to the typed-name
        // rules: the identity provider owns it, and it must never stop a follow or a sign-in.
        subscriber.DisplayName = SubscriberDisplayName.Normalise(identity.DisplayName) ?? subscriber.DisplayName;

        // The organisation is one fact about the subscriber, not several independent ones: each
        // update replaces the whole snapshot (name, URN, LA, type and UKPRN together) with what the
        // identity provider says now. Someone who moved from a school to a trust with no URN or
        // UKPRN is filed under the trust, without the school's URN, LA and UKPRN. A blank claim
        // means the organisation has none.
        subscriber.OrganisationName = Blank(identity.OrganisationName);
        subscriber.OrganisationUrn = Blank(identity.OrganisationUrn);
        subscriber.OrganisationLaestab = NormaliseLaestab(identity.OrganisationLaestab);
        subscriber.OrganisationTypeId = Blank(identity.OrganisationTypeId);
        subscriber.Ukprn = Blank(identity.Ukprn);
        subscriber.LastSeenAtUtc = nowUtc;
    }

    /// <summary>
    /// What a later follow or join does to an existing row: note that the person was seen, and
    /// nothing more. A session keeps the claims it signed in with, so an older session still alive
    /// after the person signed in again under another organisation would otherwise file them back
    /// under the old one. Only <see cref="Apply"/>, at sign-in, replaces the organisation.
    /// </summary>
    public static void Touch(Subscriber subscriber, DateTime nowUtc) => subscriber.LastSeenAtUtc = nowUtc;

    // Digits only, so the local-authority filter and a mailing-list export can match on a prefix
    // whether the claim arrived as "933/4070" or "9334070". Blank becomes null.
    private static string? NormaliseLaestab(string? laestab)
    {
        var digits = LaestabNormaliser.Normalise(laestab);
        return digits.Length == 0 ? null : digits;
    }

    // Claims enrichment turns a missing organisation_name, organisation_urn or organisation_laestab
    // into an empty string, and leaves organisation_type_id off the identity when the organisation
    // has no type. Both forms of "this organisation has none" are stored as null.
    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
