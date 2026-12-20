using System.Runtime.CompilerServices;
using DfE.CheckPerformanceData.Infrastructure.Authentication;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web;

// Static Razor-source assertions for Views/Cookies/Index.cshtml, in the hostless style of
// LandingPageViewRenderTests. The essential-cookie table must list every cookie the service sets.
public sealed class CookiesViewRenderTests
{
    private static string ReadView()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFilePath())!, "..", "..", ".."));
        return File.ReadAllText(Path.Combine(repoRoot,
            "src", "DfE.CheckPerformanceData.Web", "Views", "Cookies", "Index.cshtml"));
    }

    private static string ThisFilePath([CallerFilePath] string path = "") => path;

    [Fact]
    public void The_essential_cookie_table_lists_the_claimed_email_cookie()
    {
        var view = ReadView();

        var row = view[view.IndexOf(SubscriberClaimNotice.CookieName, StringComparison.Ordinal)..];
        Assert.Contains("10 minutes", row[..row.IndexOf("</tr>", StringComparison.Ordinal)]);
    }

    [Fact]
    public void The_essential_cookie_intro_does_not_claim_the_cookies_hold_no_personal_data()
    {
        Assert.DoesNotContain("do not store any personally identifiable information", ReadView());
    }
}
