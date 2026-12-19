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
}
