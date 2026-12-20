using System.Reflection;
using DfE.CheckPerformanceData.Web.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web;

// The app registers no global antiforgery filter (no AutoValidateAntiforgeryToken in the MVC
// options), so a POST action without [ValidateAntiForgeryToken] has no CSRF protection at all.
// This guard reads the compiled Web assembly: every POST action must carry the attribute on the
// action or its controller, or be listed below with the reason it does not need it.
public sealed class AntiForgeryGuardTests
{
    private static readonly Assembly WebAssembly = typeof(HttpResponseExtensions).Assembly;

    // Actions that take a POST without a browser form and token. Key: "Controller.Action".
    // The reason lives here so a reader can tell an exclusion from an oversight.
    private static readonly Dictionary<string, string> PostActionsWithoutToken = new()
    {
        // One-click unsubscribe (RFC 8058): the mail client posts the link without a page, a
        // cookie or a token. The unguessable token in the URL is the capability.
        ["NotificationLinksController.Unsubscribe"] =
            "one-click unsubscribe posted by a mail client; the URL token is the capability",
        // Development tools. Each is switched off by Dev:ToolsEnabled and refuses in production,
        // and the E2E and UAT scripts post to them without a page.
        ["DevEgressController.Cleanup"] = "development tool, off in production",
        ["DevEgressController.Seed"] = "development tool, off in production",
        ["DevGuidanceCopyController.Copy"] = "development tool, off in production",
        ["DevImpersonationController.Admin"] = "development sign-in, off in production",
        ["DevImpersonationController.AdminSession"] = "development sign-in, off in production",
        ["DevImpersonationController.AsUser"] = "development sign-in, off in production",
        ["DevImpersonationController.Clear"] = "development sign-in, off in production",
        ["DevImpersonationController.Editor"] = "development sign-in, off in production",
        ["DevImpersonationController.Independent"] = "development sign-in, off in production",
        ["DevPipelineController.CleanupE2eRequests"] = "development tool, off in production",
        ["DevPipelineController.SubmitRequest"] = "development tool, off in production",
        ["DevQueueSeedController.InjectFailureDemo"] = "development tool, off in production",
        ["DevQueueSeedController.SeedDeadLetter"] = "development tool, off in production",
        ["DevUatController.Drive"] = "development tool, off in production",
        ["DevUatController.InjectFailure"] = "development tool, off in production",
        ["DevUatController.SeedDlq"] = "development tool, off in production",
    };

    [Fact]
    public void EveryWebControllerPostAction_HasValidateAntiForgeryTokenUnlessAllowlisted()
    {
        var missing = PostActions()
            .Where(a => !HasToken(a))
            .Select(Describe)
            .Where(name => !PostActionsWithoutToken.ContainsKey(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(missing.Count == 0,
            "POST actions without [ValidateAntiForgeryToken]: " + string.Join(", ", missing));
    }

    [Fact]
    public void TheAllowlist_NamesOnlyRealPostActionsThatStillLackTheToken()
    {
        var lacking = PostActions().Where(a => !HasToken(a)).Select(Describe).ToHashSet();

        var stale = PostActionsWithoutToken.Keys.Where(k => !lacking.Contains(k)).ToList();

        Assert.True(stale.Count == 0, "Allowlist entries that are not needed: " + string.Join(", ", stale));
    }

    // The form tag helper adds the token only when the form uses asp-action or asp-route. A form
    // that sets its own action attribute posts no token unless the view adds one.
    [Fact]
    public void EveryPostFormWithAPlainActionAttribute_RendersTheToken()
    {
        var views = Path.Combine(RepoRoot(), "src", "DfE.CheckPerformanceData.Web", "Views");
        var formPattern = new System.Text.RegularExpressions.Regex(
            @"<form\b(?<attrs>[^>]*)>(?<body>.*?)</form>",
            System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        var missing = new List<string>();
        var checkedForms = 0;
        foreach (var file in Directory.EnumerateFiles(views, "*.cshtml", SearchOption.AllDirectories))
        {
            foreach (System.Text.RegularExpressions.Match form in formPattern.Matches(File.ReadAllText(file)))
            {
                var attrs = form.Groups["attrs"].Value;
                var isPost = attrs.Contains("method=\"post\"", StringComparison.OrdinalIgnoreCase);
                var plainAction = System.Text.RegularExpressions.Regex.IsMatch(attrs, @"(^|\s)action=");
                var hasToken = form.Groups["body"].Value.Contains("AntiForgeryToken()", StringComparison.Ordinal)
                    || attrs.Contains("asp-antiforgery=\"true\"", StringComparison.OrdinalIgnoreCase);
                // Only the one form that posts to the one-click action is exempt. Any other form in
                // the same view is checked like every other form.
                var exempt = Path.GetFileName(file) == "Unsubscribe.cshtml"
                    && Path.GetFileName(Path.GetDirectoryName(file)) == "Notifications"
                    && System.Text.RegularExpressions.Regex.IsMatch(
                        attrs, @"(^|\s)action=""/notifications/unsubscribe/@Model\.Token""");
                if (isPost && plainAction)
                {
                    checkedForms++;
                }

                // The unsubscribe page posts to the one-click action, which takes no token (see the list above).
                if (isPost && plainAction && !hasToken && !exempt)
                {
                    missing.Add(Path.GetRelativePath(views, file));
                }
            }
        }

        Assert.True(checkedForms > 0, "The scan found no post forms with a plain action attribute.");
        Assert.True(missing.Count == 0, "Post forms with a plain action and no token: " + string.Join(", ", missing));
    }

    private static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", "..", ".."));

    private static IEnumerable<MethodInfo> PostActions() => WebAssembly.GetTypes()
        .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
        .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        .Where(m => m.GetCustomAttribute<NonActionAttribute>() is null)
        .Where(IsPost);

    private static bool IsPost(MethodInfo method) =>
        method.GetCustomAttributes<HttpMethodAttribute>(inherit: true)
            .Any(a => a.HttpMethods.Contains("POST", StringComparer.OrdinalIgnoreCase));

    private static bool HasToken(MethodInfo method) =>
        method.GetCustomAttributes<ValidateAntiForgeryTokenAttribute>(inherit: true).Any() ||
        method.DeclaringType!.GetCustomAttributes<ValidateAntiForgeryTokenAttribute>(inherit: true).Any() ||
        method.DeclaringType!.GetCustomAttributes<AutoValidateAntiforgeryTokenAttribute>(inherit: true).Any();

    private static string Describe(MethodInfo method) => $"{method.DeclaringType!.Name}.{method.Name}";
}
