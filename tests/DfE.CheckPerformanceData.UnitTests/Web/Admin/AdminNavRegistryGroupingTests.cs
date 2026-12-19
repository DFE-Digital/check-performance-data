using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Admin;

// Hierarchy-shape assertions: defends against future tenant phases adding tiles whose
// ParentKey does not match an existing group, or registrations that collide on Key.
public sealed class AdminNavRegistryGroupingTests
{
	private static IReadOnlyList<IAdminNavEntry> ResolveEntries()
	{
		var services = new ServiceCollection();
		services.AddAdminNavEntries(includeSampleSearchData: true);
		var provider = services.BuildServiceProvider();
		return provider.GetServices<IAdminNavEntry>().ToList();
	}

	// --- Groups_Have_Null_ParentKey ---

	[Fact]
	public void Groups_Have_Null_ParentKey()
	{
		var entries = ResolveEntries();

		var groups = entries.Where(e => e.ParentKey is null).ToList();

		// Nine: the Amendment requests group was retired (its per-window requests page is reached
		// from the windows table now) and the Storage administration group went with the blob
		// browser moving under Danger zone, which is itself a root group registered everywhere;
		// plus the Data egress group (AB#294553); plus the Audit log root tile (AB#294592), a root
		// with a URL and no children like Dashboard. Manage windows is a top-level link: the Window
		// administration group went when it held that one tile only. Plus the Notifications group
		// and the View as an establishment root tile.
		Assert.Equal(10, groups.Count);
		var groupKeys = groups.Select(g => g.Key).ToHashSet();
		Assert.Contains("dashboard", groupKeys);
		Assert.Contains("cms-admin", groupKeys);
		Assert.Contains("system-admin", groupKeys);
		Assert.DoesNotContain("storage-admin", groupKeys);
		Assert.Contains("danger-zone", groupKeys);
		Assert.DoesNotContain("window-admin", groupKeys);
		Assert.Contains("manage-window", groupKeys);
		Assert.Contains("messages-group", groupKeys);
		Assert.Contains("egress-group", groupKeys);
		Assert.Contains("audit-log", groupKeys);
		Assert.Contains("notifications-group", groupKeys);
	}

	// --- Tiles_Have_NonNull_ParentKey_Matching_An_Existing_Entry ---

	[Fact]
	public void Tiles_Have_NonNull_ParentKey_Matching_An_Existing_Entry()
	{
		var entries = ResolveEntries();

		// With deep (3-4 level) nesting a ParentKey may reference either a top-level group
		// or an intermediate entry; every ParentKey must still resolve to a registered Key.
		var allKeys = entries.Select(e => e.Key).ToHashSet();
		var tiles = entries.Where(e => e.ParentKey is not null).ToList();

		Assert.NotEmpty(tiles);
		foreach (var tile in tiles)
		{
			Assert.Contains(tile.ParentKey!, allKeys);
		}
	}

    // --- All_Keys_Are_Unique_Across_Registrations ---

    [Fact]
	public void All_Keys_Are_Unique_Across_Registrations()
	{
		var entries = ResolveEntries();

		var keys = entries.Select(e => e.Key).ToList();

		// 43: the Amendment requests group and its Uncommitted requests tile were retired
		// together and the Storage administration group went when the blob browser moved under
		// Danger zone, which this overload registers along with the browser but without the
		// gated Reset seed data tile — plus the Data egress group and its Start a new egress
		// tile (AB#294553) and its Egress runs tile (AB#294590) and the Audit log root tile (AB#294592),
		// and the Home page banners CMS tile (#566).
		// The Site assets tile (#429) is new. The Create new window tile went: a new window starts from the button on Manage windows.
		// That left Manage windows alone in Window administration, so the group went as well.
		// Plus the Notifications group, its Email templates tile, its Mailing lists tile, its
		// Subscribers tile, its Pages tile, its Email rules tile, its Statistics tile, its Send history tile, its
		// Email log tile and its Email settings tile. Plus the View as an establishment tile.
		// Plus the Media library tile and the Contact us messages tile.
		Assert.Equal(47, keys.Count);
		Assert.Equal(keys.Count, keys.Distinct().Count());
	}

	// --- RulesEngine_Queues_Is_RulesEngineGroup_Child_Order_20_Live ---

	[Fact]
	public void RulesEngine_Queues_Is_RulesEngineGroup_Child_Order_20_Live()
	{
		var entries = ResolveEntries();

		var rulesEngine = entries.Single(e => e.Key == "rules-engine");

		Assert.Equal("rules-engine-group", rulesEngine.ParentKey);
		Assert.Equal(20, rulesEngine.Order);
		Assert.True(rulesEngine.Enabled);
		Assert.Equal("/admin/queues", rulesEngine.Url);
	}

	// --- CmsAdmin_Group_Has_Order_10_And_SystemAdmin_Has_Order_20 ---

	[Fact]
	public void CmsAdmin_Group_Has_Order_10_And_SystemAdmin_Has_Order_20()
	{
		var entries = ResolveEntries();

		var cms = entries.Single(e => e.Key == "cms-admin");
		var system = entries.Single(e => e.Key == "system-admin");

		Assert.Null(cms.ParentKey);
		Assert.Equal(10, cms.Order);
		Assert.Null(system.ParentKey);
		Assert.Equal(20, system.Order);
	}
}
