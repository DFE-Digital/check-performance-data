using System.Runtime.CompilerServices;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web;

// AB#298317 review: SignOutLink.For is the one place that decides where "Sign out" goes (real DfE
// auth → DfE sign-out; impersonation → cookie clear). _Layout and Check your pupil data already
// use it; the admin layout re-derived the same answer inline, so a future change to sign-out would
// have silently diverged for /admin.
public sealed class AdminLayoutRenderTests
{
    private static string ReadAdminLayout()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFilePath())!, "..", "..", ".."));
        return File.ReadAllText(Path.Combine(repoRoot,
            "src", "DfE.CheckPerformanceData.Web", "Views", "Shared", "_AdminLayout.cshtml"));
    }

    private static string ThisFilePath([CallerFilePath] string path = "") => path;

    [Fact]
    public void Admin_layout_resolves_sign_out_through_SignOutLink()
    {
        var layout = ReadAdminLayout();

        Assert.Contains("SignOutLink.For(Context, Url)", layout);
        // Neither branch of the old inline ternary may survive.
        Assert.DoesNotContain("\"/dev/impersonate/clear\"", layout);
        Assert.DoesNotContain("Url.Action(\"DfeSignOut\"", layout);
    }

    // Subscriber personal data (addresses, names, search terms) renders directly on
    // /admin/notifications/* pages and in their URLs. A tag manager or session-recording script
    // running there would see all of it regardless of server-side masking, so none of the three
    // partials that load one may render outside the guard.
    [Fact]
    public void ThirdPartyAnalyticsPartials_AreGuardedByTheFullyRedactedPathCheck()
    {
        var layout = ReadAdminLayout();

        Assert.Contains(
            "var suppressThirdPartyAnalytics = QueryRedaction.SuppressesThirdPartyAnalytics(Context.Request.Path.Value);",
            layout);

        foreach (var partial in new[] { "_GtmHead", "_ClarityHead", "_GtmBody" })
        {
            var callIndex = layout.IndexOf($"Html.PartialAsync(\"{partial}\")", StringComparison.Ordinal);
            Assert.True(callIndex >= 0, $"{partial} is not rendered at all.");

            var guardIndex = layout.LastIndexOf(
                "@if (!suppressThirdPartyAnalytics)", callIndex, StringComparison.Ordinal);
            Assert.True(guardIndex >= 0, $"{partial} is not preceded by the suppression guard.");

            // Nothing unguarded between the "if" and the partial call — the nearest preceding
            // closing brace, if any, must belong to something before the guard, not close it
            // early.
            var closeBeforeCall = layout.LastIndexOf('}', callIndex);
            Assert.True(closeBeforeCall < guardIndex || closeBeforeCall > callIndex,
                $"{partial}'s guard block appears to close before the partial call.");
        }
    }

    // The confirmation-link page carries a live token and a stranger-typed name, so it needs the
    // same third-party suppression as the admin notifications screens, even though it is rendered
    // through the public layout rather than the admin one.
    [Fact]
    public void PublicLayout_SuppressesThirdPartyAnalytics_OnTheConfirmSignupPath()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFilePath())!, "..", "..", ".."));
        var layout = File.ReadAllText(Path.Combine(repoRoot,
            "src", "DfE.CheckPerformanceData.Web", "Views", "Shared", "_Layout.cshtml"));

        Assert.Contains(
            "var suppressThirdPartyAnalytics = QueryRedaction.SuppressesThirdPartyAnalytics(Context.Request.Path.Value);",
            layout);

        foreach (var partial in new[] { "_GtmHead", "_ClarityHead", "_GtmBody" })
        {
            var callIndex = layout.IndexOf($"Html.PartialAsync(\"{partial}\")", StringComparison.Ordinal);
            Assert.True(callIndex >= 0, $"{partial} is not rendered at all.");

            var guardIndex = layout.LastIndexOf(
                "@if (!suppressThirdPartyAnalytics)", callIndex, StringComparison.Ordinal);
            Assert.True(guardIndex >= 0, $"{partial} is not preceded by the suppression guard.");
        }
    }
}
