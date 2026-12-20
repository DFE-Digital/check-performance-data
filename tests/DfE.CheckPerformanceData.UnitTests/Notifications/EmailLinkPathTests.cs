using System.Reflection;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Controllers;
using Microsoft.AspNetCore.Mvc;

namespace DfE.CheckPerformanceData.UnitTests.Notifications;

// The token link builders, the redaction prefixes and the routes that serve the links must agree.
// A route rename or a prefix change that leaves the others behind fails here.
public sealed class EmailLinkPathTests
{
    private const string Token = "AbC123_-xYz0987654321AbC123_-xYz0987654321q";

    public static TheoryData<string, Type, string> Builders => new()
    {
        {
            EmailLinkRedaction.ConfirmPath(Token), typeof(NotificationSignupConfirmationController),
            nameof(NotificationSignupConfirmationController.ConfirmSignup)
        },
        {
            EmailLinkRedaction.PreferencesPath(Token), typeof(NotificationLinksController),
            nameof(NotificationLinksController.TokenPreferences)
        },
        {
            EmailLinkRedaction.UnsubscribePath(Token), typeof(NotificationLinksController),
            nameof(NotificationLinksController.ConfirmUnsubscribe)
        }
    };

    [Theory]
    [MemberData(nameof(Builders))]
    public void EachBuiltPath_MatchesTheGetRouteThatServesIt(string path, Type controller, string action)
    {
        var classTemplate = controller.GetCustomAttribute<RouteAttribute>()!.Template;
        var actionTemplates = controller.GetMethods()
            .Where(m => m.Name == action)
            .SelectMany(m => m.GetCustomAttributes<HttpGetAttribute>())
            .Select(a => a.Template)
            .ToList();

        var routes = actionTemplates.Select(t => $"{classTemplate.TrimEnd('/')}/{t}".Replace("{token}", Token));
        Assert.Contains(path, routes);
    }

    [Theory]
    [MemberData(nameof(Builders))]
    public void EachBuiltPath_StartsWithARedactionPrefix_AndLosesItsToken(string path, Type controller, string action)
    {
        _ = controller;
        _ = action;
        Assert.Contains(EmailLinkRedaction.TokenPathPrefixes, prefix => path == prefix + Token);
        Assert.Equal(
            path[..^Token.Length] + EmailLinkRedaction.Marker,
            EmailLinkRedaction.Redact(path));
    }

    // Routes with a token that are not email links. Each controller sets no-store and no-referrer
    // itself. A new entry needs a reason.
    private static readonly Dictionary<string, string> NotEmailLinks = new()
    {
        ["/share/{token}"] = "dashboard share link, outside the notifications area",
        ["/wallboard/{token}"] = "wallboard link, outside the notifications area"
    };

    // Every route that takes a token is either an email link, and then the request log, the
    // analytics and the referrer policy all hide its token, or it is a listed exception. A new token
    // route that misses the redaction prefixes fails here.
    [Fact]
    public void EveryTokenRoute_IsHiddenFromTheLogsTheAnalyticsAndTheReferrer()
    {
        var templates = typeof(NotificationLinksController).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .SelectMany(controller => controller
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .SelectMany(m => m.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>())
                .Where(a => a.Template is not null)
                .Select(a => FullTemplate(controller, a.Template!)))
            .Where(t => t.Contains("{token", StringComparison.OrdinalIgnoreCase))
            .Distinct()
            .ToList();

        Assert.NotEmpty(templates);
        var exposed = templates
            .Where(t => !NotEmailLinks.ContainsKey(t))
            .Where(t =>
            {
                var path = Fill(t);
                return !DfE.CheckPerformanceData.Web.Analytics.QueryRedaction.SuppressesThirdPartyAnalytics(path)
                    || DfE.CheckPerformanceData.Web.Analytics.QueryRedaction.RedactPath(path)!.Contains(Token)
                    || EmailLinkRedaction.Redact(path).Contains(Token);
            })
            .ToList();

        Assert.Empty(exposed);
        Assert.All(NotEmailLinks.Keys, t => Assert.Contains(t, templates));
    }

    private static string FullTemplate(Type controller, string template)
    {
        if (template.StartsWith('/') || template.StartsWith("~/", StringComparison.Ordinal))
        {
            return "/" + template.TrimStart('~', '/');
        }

        var classTemplate = controller.GetCustomAttribute<RouteAttribute>()?.Template;
        return "/" + (classTemplate is null ? template : $"{classTemplate.Trim('/')}/{template}");
    }

    private static string Fill(string template) => System.Text.RegularExpressions.Regex.Replace(
        template, @"\{(?<name>[a-zA-Z]+)[^}]*\}",
        m => m.Groups["name"].Value.Equals("token", StringComparison.OrdinalIgnoreCase)
            ? Token
            : Guid.Empty.ToString());
}
