using System.Reflection;
using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.Web.Controllers;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Views;

// Every notifications admin view folder's _ViewStart must point at
// _NotificationsAdminLayout, so the status banner and back-link/flash-banner sections are never
// silently missing from a new page. Rather than hand-listing the eight folders (which a ninth
// page could join without this test noticing), this discovers them from the controllers
// themselves: any [Route]-free controller with at least one HttpGet/HttpPost route under
// /admin/notifications is assumed, by this codebase's naming convention, to render from
// Views/{ControllerNameWithoutController}.
public sealed class NotificationsLayoutTests
{
    private static readonly Regex NotificationsRoute = new(
        @"^/?admin/notifications(/|$)", RegexOptions.Compiled);

    private static IEnumerable<Type> NotificationsControllers() =>
        typeof(NotifySettingsController).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(Controller)) && !t.IsAbstract)
            .Where(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .SelectMany(m => m.GetCustomAttributes())
                .OfType<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>()
                .SelectMany(a => a.Template is null ? [] : new[] { a.Template })
                .Any(route => NotificationsRoute.IsMatch(route)));

    private static string ViewFolderFor(Type controller)
    {
        const string suffix = "Controller";
        var name = controller.Name;
        return name.EndsWith(suffix, StringComparison.Ordinal) ? name[..^suffix.Length] : name;
    }

    private static string ReadViewStart(string folder)
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "DfE.CheckPerformanceData.Web", "Views", folder, "_ViewStart.cshtml"));
        Assert.True(File.Exists(path), $"No _ViewStart.cshtml for {folder} at {path}");
        return File.ReadAllText(path);
    }

    [Fact]
    public void DiscoversTheThirteenKnownNotificationsAdminControllers()
    {
        // Pins the discovery mechanism itself: if this count drifts, either a controller's routes
        // changed shape (and the regex needs a look) or a new notifications page arrived and
        // should be covered below by construction, not by editing a hard-coded list.
        var folders = NotificationsControllers().Select(ViewFolderFor).OrderBy(f => f).ToList();

        Assert.Equal(
            new[]
            {
                "DevImpersonationEmail", "EmailLog", "EmailTemplateTestSend", "EmailTemplatesAdmin", "MailingListAdmin", "PageFollowerAdmin",
                "NotificationRules", "NotificationSends", "NotificationStats",
                "NotificationSuppressions", "NotifySettings", "NotifyTestEmail", "SubscriberAdmin"
            }.OrderBy(f => f),
            folders);
    }

    [Fact]
    public void EveryNotificationsAdminViewFolder_ViewStartUsesTheNotificationsAdminLayout()
    {
        foreach (var controller in NotificationsControllers())
        {
            var folder = ViewFolderFor(controller);
            var viewStart = ReadViewStart(folder);

            Assert.True(
                viewStart.Contains("_NotificationsAdminLayout", StringComparison.Ordinal),
                $"{folder}/_ViewStart.cshtml does not use _NotificationsAdminLayout");
        }
    }

    [Fact]
    public void NoNotificationsAdminViewFolder_ViewStartSetsTheOldAdminLayoutDirectly()
    {
        foreach (var controller in NotificationsControllers())
        {
            var folder = ViewFolderFor(controller);
            var viewStart = ReadViewStart(folder);

            Assert.DoesNotContain("Layout = \"_AdminLayout\"", viewStart);
        }
    }
}
