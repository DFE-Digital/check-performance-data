using System.Runtime.CompilerServices;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Views;

// The windows list, the window pages and the requests page are admin pages. They render under the
// admin layout, so an admin keeps the admin sidebar and styling on them.
public sealed class WindowAdminLayoutSourceTests
{
    [Theory]
    [InlineData("WindowAdmin")]
    [InlineData("AdminRequests")]
    public void The_views_render_under_the_admin_layout(string folder)
        => Assert.Contains("Layout = \"_AdminLayout\";", File.ReadAllText(Path.Combine(
            RepoRoot, "src", "DfE.CheckPerformanceData.Web", "Views", folder, "_ViewStart.cshtml")));

    private static string RepoRoot => Path.GetFullPath(Path.Combine(
        Path.GetDirectoryName(ThisFilePath())!, "..", "..", "..", ".."));

    private static string ThisFilePath([CallerFilePath] string path = "") => path;
}
