using System.Security.Claims;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Controllers;
using Microsoft.AspNetCore.Authentication;

namespace DfE.CheckPerformanceData.Web.Authentication;

// Pure mapping from cypd-dev-impersonation cookie value to an AuthenticationTicket.
// Split out from DevImpersonationAuthHandler so it's directly unit-testable without
// the IOptionsMonitor + ILoggerFactory plumbing the handler base class requires.
public static class DevImpersonationTicketBuilder
{
    private const string SyntheticName = "Dev impersonation user";

    // Each role is its own person: the notification service keys subscribers on the name
    // identifier and the email, so one shared pair made an admin and an editor following the same
    // page count as one follower. The editor keeps the id every role used to share, because journey
    // E2E tests seed data against it. User is the default address.
    private static readonly Dictionary<string, (string Id, string Email)> RoleIdentities = new()
    {
        [DevImpersonationConstants.EditorValue] = ("00000000-0000-0000-0000-000000000001", "dev-impersonation-editor@dev.test"),
        [DevImpersonationConstants.UserValue] = ("00000000-0000-0000-0000-000000000002", "dev-impersonation-user@dev.test"),
        [DevImpersonationConstants.AdminValue] = ("00000000-0000-0000-0000-000000000003", "dev-impersonation-admin@dev.test"),
        [DevImpersonationConstants.IndependentUserValue] = ("00000000-0000-0000-0000-000000000004", "dev-impersonation-independent@dev.test")
    };

    /// <summary>The "user" role's address, and the fallback when the role is unknown.</summary>
    public const string SyntheticEmail = "dev-impersonation-user@dev.test";

    /// <summary>The address the given impersonation cookie value is known by when no override is set.</summary>
    public static string SyntheticEmailFor(string? cookieValue) =>
        cookieValue is not null && RoleIdentities.TryGetValue(cookieValue, out var identity)
            ? identity.Email
            : SyntheticEmail;

    // Synthetic org claims matching seeded dev data so the LandingPage does not
    // challenge through real DfE Sign-In. These match Kingsmead School (one of the
    // seeded schools in SeedPupilData.cs) so pupil data resolves correctly.
    private const string SyntheticOrganisationId = "mock-organisation-id";
    private const string SyntheticOrganisationName = "Kingsmead School";
    private const string SyntheticOrganisationUrn = "142313";
    private const string SyntheticOrganisationLaestab = "860/4070";
    private const string SyntheticOrganisationTypeId = "1";

    // GIAS establishment type "11" (Other Independent School). Journey conditions read this claim
    // through CurrentUserService, and the two independent-related removal reasons are gated on it
    // in opposite polarities — so a dev session that cannot express an independent school cannot
    // exercise either one. Only the IndependentUserValue cookie claims it.
    private const string IndependentOrganisationTypeId = "11";

    // Abingdon School: the seeded independent school (SeedPupilData.cs). The independent
    // session signs in as this school, so its own data resolves. Its generated pupil names
    // match Kingsmead's, so journeys that search for a pupil resolve the same pupil.
    private const string AbingdonOrganisationName = "Abingdon School";
    private const string AbingdonOrganisationUrn = "123312";
    private const string AbingdonOrganisationLaestab = "931/6095";

    // emailOverride is the address a developer chose on the Email settings page, so that the
    // emails this synthetic user is sent reach a real inbox. It arrives in a cookie, so anything
    // that is not a bare address is ignored and the synthetic one kept.
    public static AuthenticationTicket? TryBuild(string cookieValue, string? emailOverride = null)
    {
        if (!RoleIdentities.TryGetValue(cookieValue, out var identityForRole))
        {
            return null;
        }

        var isIndependent = cookieValue == DevImpersonationConstants.IndependentUserValue;
        var email = EmailAddressNormaliser.TryNormalise(emailOverride, out var normalised)
            ? normalised
            : identityForRole.Email;

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, identityForRole.Id),
            new(ClaimTypes.Name, SyntheticName),
            new(ClaimTypes.Email, email),
            new("organisation_id", SyntheticOrganisationId),
            new("organisation_name", isIndependent ? AbingdonOrganisationName : SyntheticOrganisationName),
            new("organisation_urn", isIndependent ? AbingdonOrganisationUrn : SyntheticOrganisationUrn),
            new("organisation_laestab", isIndependent ? AbingdonOrganisationLaestab : SyntheticOrganisationLaestab),
            new("organisation_type_id",
                isIndependent ? IndependentOrganisationTypeId : SyntheticOrganisationTypeId)
        };

        // Same role as EditorValue: this value varies the organisation type only, so it grants no
        // capability the editor value does not already grant.
        if (cookieValue == DevImpersonationConstants.EditorValue || isIndependent)
        {
            claims.Add(new Claim(ClaimTypes.Role, WikiConstants.EditorRole));
        }

        // Admin implies editor (one-way hierarchy). Stamping both role claims here
        // means every existing [Authorize(Roles = WikiConstants.EditorRole)] endpoint
        // automatically accepts an admin principal without any per-endpoint change.
        // The reverse is NOT true — an editor cookie never grants admin access.
        if (cookieValue == DevImpersonationConstants.AdminValue)
        {
            claims.Add(new Claim(ClaimTypes.Role, WikiConstants.AdminRole));
            claims.Add(new Claim(ClaimTypes.Role, WikiConstants.EditorRole));
        }

        var identity = new ClaimsIdentity(claims, DevImpersonationConstants.Scheme);
        var principal = new ClaimsPrincipal(identity);
        return new AuthenticationTicket(principal, DevImpersonationConstants.Scheme);
    }
}
