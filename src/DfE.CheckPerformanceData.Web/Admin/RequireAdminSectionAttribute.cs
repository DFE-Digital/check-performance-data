using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.Logging;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Impersonation;
using DfE.CheckPerformanceData.Web.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Web.Admin;

// Authorises the current request against the AdminSectionAccess grid rather than a
// hard-coded role. Every controller under /admin is gated with this attribute (or
// AllowAny variant), so admins configure who reaches what from the Role settings page
// alone — no code change required to widen or narrow access.
//
// Two flavours:
//
//   [RequireAdminSection("app-logs")]                     — the standard case: user must
//                                                           have that specific section granted.
//
//   [RequireAdminSection(AllowAnyGrantedSection = true)]  — used only on the /admin landing
//                                                           page. Any grant at all is enough.
//                                                           Users who reach the landing then
//                                                           see the sidebar filtered to the
//                                                           sections they actually have.
//
// A refused signed-in user goes to the no access page (#931). The page tells them what to do
// next.
//
// A refused signed-in user is logged under AccessRefusalLog.AccessRefused (#612) — see that class.
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class RequireAdminSectionAttribute : Attribute, IAsyncAuthorizationFilter
{
    public RequireAdminSectionAttribute() { }
    public RequireAdminSectionAttribute(string sectionKey) => SectionKey = sectionKey;

    /// <summary>Where a refused signed-in user goes (AccountController.NoAccess).</summary>
    public const string NoAccessPath = "/Account/NoAccess";

    /// <summary>The section-key from AdminNavKeys/DefaultAdminAccessSeeder that gates this action.</summary>
    public string? SectionKey { get; init; }

    /// <summary>When true, any granted section is sufficient (used for the /admin landing).</summary>
    public bool AllowAnyGrantedSection { get; init; }

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        // Anonymous users get redirected to sign-in via the normal challenge pipeline,
        // consistent with [Authorize].
        var user = context.HttpContext.User;
        if (user?.Identity is null || !user.Identity.IsAuthenticated)
        {
            context.Result = new ChallengeResult();
            return;
        }

        bool allowed;
        if (SectionKey == AdminNavKeys.Impersonation)
        {
            // The grid decides, but a dev impersonation identity is always refused. The policy
            // knows both rules. Fail closed if it is not registered.
            var impersonation = context.HttpContext.RequestServices.GetService<ImpersonationAccessPolicy>();
            allowed = impersonation is not null && await impersonation.CanAccessAsync(user);
        }
        else if (context.HttpContext.RequestServices.GetService<IAdminAccessPolicy>() is not { } policy)
        {
            // Fail closed: if the policy service is not registered, nobody gets in.
            allowed = false;
        }
        else if (AllowAnyGrantedSection)
        {
            var grants = await policy.GetAllGrantsAsync();
            allowed = grants
                .Select(g => g.RoleName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Any(user.IsInRole);
        }
        else if (!string.IsNullOrWhiteSpace(SectionKey))
        {
            allowed = await policy.CanAccessAsync(user, SectionKey);
        }
        else
        {
            // Misconfigured attribute usage — a section-key or AllowAnyGrantedSection is required.
            throw new InvalidOperationException(
                "RequireAdminSection requires either a section key or AllowAnyGrantedSection = true.");
        }

        if (!allowed)
        {
            // A signed-in user at an admin URL they are not granted is the shape of someone
            // probing, so the refusal is logged with who, what and where (#612) — the user id
            // only, never a name or email. Resolved from the request services like the policy
            // above, because an attribute has no constructor injection; a container without
            // logging still refuses, it just says nothing. The query string is left out of the
            // path on purpose: it can carry search terms.
            context.HttpContext.RequestServices.GetService<ILogger<RequireAdminSectionAttribute>>()
                ?.AdminSectionRefused(
                    RequestLogEnrichment.UserId(context.HttpContext),
                    AllowAnyGrantedSection ? AccessRefusalLog.AnyGrantedSection : SectionKey!,
                    context.HttpContext.Request.Path);

            // A redirect, not a 403: the status-code pages would show a 403 as "Page not found".
            context.Result = new RedirectResult(NoAccessPath);
        }
    }
}
