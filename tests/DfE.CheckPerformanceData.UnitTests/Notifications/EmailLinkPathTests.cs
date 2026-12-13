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

    public static TheoryData<string, string> Builders => new()
    {
        { EmailLinkRedaction.ConfirmPath(Token), nameof(NotificationsController.ConfirmSignup) },
        { EmailLinkRedaction.PreferencesPath(Token), nameof(NotificationsController.TokenPreferences) },
        { EmailLinkRedaction.UnsubscribePath(Token), nameof(NotificationsController.ConfirmUnsubscribe) }
    };

    [Theory]
    [MemberData(nameof(Builders))]
    public void EachBuiltPath_MatchesTheGetRouteThatServesIt(string path, string action)
    {
        var classTemplate = typeof(NotificationsController).GetCustomAttribute<RouteAttribute>()!.Template;
        var actionTemplates = typeof(NotificationsController).GetMethods()
            .Where(m => m.Name == action)
            .SelectMany(m => m.GetCustomAttributes<HttpGetAttribute>())
            .Select(a => a.Template)
            .ToList();

        var routes = actionTemplates.Select(t => $"{classTemplate.TrimEnd('/')}/{t}".Replace("{token}", Token));
        Assert.Contains(path, routes);
    }

    [Theory]
    [MemberData(nameof(Builders))]
    public void EachBuiltPath_StartsWithARedactionPrefix_AndLosesItsToken(string path, string action)
    {
        _ = action;
        Assert.Contains(EmailLinkRedaction.TokenPathPrefixes, prefix => path == prefix + Token);
        Assert.Equal(
            path[..^Token.Length] + EmailLinkRedaction.Marker,
            EmailLinkRedaction.Redact(path));
    }
}
