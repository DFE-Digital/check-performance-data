# Admin users sign in with Entra ID, school users with DfE Sign-in

Date: 2026-12-10

Status: Proposed

## Context

All users sign in with DfE Sign-in (DSI) today. DSI is for external users. Schools and colleges
use it. DfE staff who administer the service also use it.

DfE wants internal staff to sign in with Entra ID, the DfE corporate identity provider. Then DSI
serves only external users.

The admin area has four roles:

| Role | Role code |
|---|---|
| Super Admin | `cypmd_admin` |
| Ops Admin | `cypmd_ops_admin` |
| Content Admin | `cypmd_content_access_user` |
| Support Admin | `cypmd_support_admin` |

Admin access is data, not code. `[RequireAdminSection]` checks the user's role claims against
the `AdminSectionAccess` grid. Admins change the grid on the Role settings page. The grid does not
know which identity provider issued a role.

With DSI, an admin role counts only when the user signs in with the Department for Education
organisation. This needs extra DSI setup in each environment, and a check of the organisation id
in `ClaimsEnrichmentService`.

Facts that affect the design:

- Fewer than 20 admin users.
- All admin users have DfE accounts in the corporate tenant, contractors included.
- Some developers use their own devices (BYOD) to access the tenant.
- The service runs on the Schools Digital platform, in test, pre-prod and production.
- Admins can see personal data about pupils.

## Decision

**One app, two sign-in schemes.** The web app keeps the DSI cookie and OIDC schemes. It adds an
Entra cookie scheme and an Entra OIDC scheme. A policy scheme selects the scheme from the route:

- `/admin/*` uses Entra.
- Every other route uses DSI.

An anonymous request to an admin page goes to the Microsoft sign-in page. An anonymous request to
a school page goes to DSI.

**Entra app roles use the existing role codes.** The Entra app registration defines four app
roles. Each role's value is the role code in the table above. `OnTokenValidated` copies each
`roles` value to a `ClaimTypes.Role` claim. The `AdminSectionAccess` grid then works with no data
change.

**The tenant replaces the organisation check.** Entra issues a token only to a user in the DfE
tenant. `OnTokenValidated` checks the token's `tid` claim against a setting. If the setting is
empty or the ids do not match, the sign-in fails. The DSI organisation id check is not built.

**Admin roles count only from Entra.** `OnTokenValidated` adds a claim that marks the user as
signed in through Entra. `RequireAdminSection` and `ImpersonationAccessPolicy` accept an admin role
only when that claim is present. A DSI user who still has an admin role code gets no admin access.
When the code cannot tell where a role came from, it refuses.

**Entra assigns the roles.** The app registration sets "assignment required". A user without a role
assignment cannot sign in to the app. The Entra team or a named owner assigns roles.

**Admin features outside `/admin` read both cookies.** The in-page CMS edit widgets, draft preview
and the "Admin" and "Search for a school" links in the service navigation appear on school-facing
routes. On those routes the app authenticates both schemes and merges the identities. School data
access still comes from the DSI identity only, through `ICurrentUserService`.

**Impersonation starts from the Entra user.** "Search for a school" stays at `/admin/impersonation`.
An Entra admin chooses a school, and impersonation adds that school on top of the Entra user. An
Entra user who is not impersonating a school cannot open a school page.

**Dev sign-ins look like Entra users.** The dev sign-ins for each admin role build a user that has
the Entra marker claim. Then local development and the E2E suite pass the same gates as production.

## Options considered

- **Keep admins on DSI**, at the Department for Education organisation. This works today, but it
  goes against the DfE direction that DSI is for external users only. Every environment needs
  extra DSI setup, and admin access depends on a DSI organisation id. Rejected.
- **A separate admin app on its own host name.** This gives the strongest isolation: separate
  cookies, a smaller attack surface on the school app, and the option of a network restriction.
  But the Web project must split, and the admin features on school pages need a new design.
  Rejected for now. A later ADR can choose it if security assurance asks for it.
- **One app, two schemes, chosen by route.** Small change. It reuses the role grid, the gates and
  the refusal logging. Accepted.
- **Entra security groups instead of app roles.** Groups can be reused across apps. But the token
  holds group object ids, which differ per tenant setup and need a mapping to role codes. App roles
  put the role code in the token. Accepted: app roles. The Entra team can still assign a group to
  an app role.

## Consequences

- No DSI work is needed for admins. The request for the Department for Education organisation to
  get access to the service, and the move of admin roles to that organisation, are not needed. The
  DSI admin role codes can be removed from DSI after the change goes live.
- `ICurrentUserService` assumes every user has an organisation. An Entra admin has none. Admin code
  must not read the organisation fields, and a school page refuses an Entra user who is not
  impersonating.
- The audit log and `AccessRefusalLog` record the Entra object id (`oid`) as the user id for
  admins.
- The no access page needs words for an Entra user who has no role: ask the role owner for a
  role assignment.
- A "compliant device" policy on the app would block BYOD developers from the admin area. If the
  Entra team applies one, test and pre-prod need a different policy from production.
- Sign-out must end the session for the scheme that the user signed in with.
- The "Admin pages" rule in `AGENTS.md`, the authentication docs and `AdminRouteGateTests` change
  to cover the Entra check.
- The change touches authentication. Its pull requests must say so.

## Open questions for the Entra team

1. Who creates and owns the app registration? Is there one registration for each environment?
2. Which credential: client secret, certificate or federated credential? What is the rotation
   policy?
3. What is the process for joiners and leavers, and who assigns roles?
4. Which Conditional Access policies apply (MFA, compliant device, location, session lifetime)?
5. How do automated tests sign in, given MFA? Are there test accounts for test and pre-prod?
6. Does the Schools Digital platform already have an Entra pattern that this service must follow?
