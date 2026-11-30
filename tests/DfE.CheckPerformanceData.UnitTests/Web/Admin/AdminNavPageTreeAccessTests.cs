using DfE.CheckPerformanceData.Application.PageTree;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Controllers.ViewModels;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Admin;

// The page tree hangs under "Content pages" and "Content blocks". Its entries follow the grant of
// the node they hang under. A role without those sections (Support Admin, #931) sees no CMS pages
// and no "CMS administration" group.
public sealed class AdminNavPageTreeAccessTests
{
    private static readonly IReadOnlyList<PageTreeNode> Pages =
    [
        new(Guid.NewGuid(), "Help", "help", "content", true,
        [
            new(Guid.NewGuid(), "Contact", "help/contact", "content", true, []),
        ]),
    ];

    private static IReadOnlyList<AdminNavNodeViewModel> Forest()
    {
        var forest = AdminNavNodeViewModel.BuildForest(
        [
            new CmsAdminGroupNavEntry(),
            new ContentPagesNavEntry(),
            new ContentBlocksNavEntry(),
        ]);
        forest = AdminNavNodeViewModel.GraftPageTree(forest, Pages);
        return AdminNavNodeViewModel.GraftContentBlockPageTree(
            forest, Pages, new HashSet<string>(["help/contact"], StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void ARoleWithNoCmsSection_SeesNoCmsGroup()
    {
        var filtered = AdminNavNodeViewModel.FilterByAccess(Forest(), _ => false);

        Assert.Empty(filtered);
    }

    [Fact]
    public void ARoleWithContentPagesOnly_SeesThePageTreeUnderContentPagesOnly()
    {
        var filtered = AdminNavNodeViewModel.FilterByAccess(Forest(), key => key == AdminNavKeys.ContentPages);

        var cms = Assert.Single(filtered);
        var pages = Assert.Single(cms.Children);
        Assert.Equal(AdminNavKeys.ContentPages, pages.Entry.Key);
        Assert.Equal(["Help"], pages.Children.Select(c => c.Entry.Title));
        Assert.Equal(["Contact"], pages.Children[0].Children.Select(c => c.Entry.Title));
    }
}
