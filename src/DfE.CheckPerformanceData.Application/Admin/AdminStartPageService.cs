using System.Security.Claims;
using DfE.CheckPerformanceData.Application.Impersonation;

namespace DfE.CheckPerformanceData.Application.Admin;

/// <summary>The page where a signed-in user starts (#931).</summary>
public enum AdminStartPage
{
    /// <summary>The school landing page. The user is not an admin, or views as a school.</summary>
    None,

    /// <summary>The Administration page.</summary>
    Administration,
}

public interface IAdminStartPageService
{
    AdminStartPage Get(ClaimsPrincipal user);
}

// Every admin role starts on the Administration page. Its tiles show what the role can open.
public sealed class AdminStartPageService(IEstablishmentViewContext? viewContext = null) : IAdminStartPageService
{
    public AdminStartPage Get(ClaimsPrincipal user) =>
        // An admin who views as a school sees that school's landing page.
        viewContext?.IsImpersonating != true && AdminRoles.IsAdmin(user)
            ? AdminStartPage.Administration
            : AdminStartPage.None;
}
