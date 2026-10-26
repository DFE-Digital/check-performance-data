using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Admin;

public sealed class AdminNavRegistryTests
{
    // --- AddAdminNavEntries_Registers_Hierarchical_Entries ---

    [Fact]
	public void AddAdminNavEntries_Registers_Hierarchical_Entries()
	{
		var services = new ServiceCollection();
		services.AddAdminNavEntries(includeSampleSearchData: true);

		using var provider = services.BuildServiceProvider();
		var entries = provider.GetServices<IAdminNavEntry>().ToList();

		// 43: the Amendment requests group and its single Uncommitted requests tile were retired
		// (the requests page is per window now, reached from the windows table) and the Storage
		// administration group went when the blob browser moved under Danger zone; the Danger
		// zone group and that browser are registered unconditionally, Reset seed data is not
		// (includeResetSeedData defaults to false) — plus the Data egress group and its
		// Start a new egress tile (AB#294553) and its Egress runs tile (AB#294590) — plus the
		// Audit log root tile (AB#294592), the Site assets tile (#429) and the Home page banners CMS
		// tile (#566); plus the Notifications group, its Email templates tile, its Mailing lists
		// tile, its Subscribers tile, its Email rules tile, its Statistics tile, its Send history
		// tile, its Email log tile and its Email settings tile. The Create new window tile went: a new window starts
		// from the button on Manage windows. That left Manage windows alone in Window
		// administration, so the group went as well.
		Assert.Equal(43, entries.Count);

		var titles = entries.Select(e => e.Title).ToList();
		Assert.Contains("Dashboard", titles);
		Assert.Contains("Audit log", titles);
		Assert.Contains("Site CSS and JavaScript", titles);
		Assert.DoesNotContain("Version retention", titles);
		Assert.Contains("Content staging import/export", titles);
		Assert.Contains("Pages", titles);
		Assert.Contains("Content blocks", titles);
		Assert.DoesNotContain("Visual regression dashboard", titles);
		Assert.Contains("Rules Engine", titles);
		Assert.Contains("Queues", titles);
		Assert.Contains("Rules Engine Queue", titles);
		Assert.Contains("Zendesk Queue", titles);
		Assert.Contains("Dead Letter Queue", titles);
		Assert.Contains("Rules Engine configuration", titles);
		Assert.Contains("CMS administration", titles);
		Assert.Contains("System administration", titles);
		Assert.Contains("Messages", titles);
		Assert.Contains("Test data", titles);
		Assert.Contains("Deleted pages", titles);
		Assert.Contains("Seed sample CMS pages", titles);
		Assert.DoesNotContain("Seed sample pages", titles);
		Assert.Contains("Seed sample search data", titles);
		Assert.Contains("Search analytics", titles);
		Assert.Contains("Search feedback", titles);
		Assert.DoesNotContain("Search messages inbox", titles);
		Assert.Contains("System settings", titles);
		Assert.DoesNotContain("CMS settings", titles);
		Assert.DoesNotContain("Storage administration", titles);
		// Blob storage browser is a Danger zone tile now, registered in every environment.
		Assert.Contains("Blob storage browser", titles);
		Assert.Contains("Danger zone", titles);
		// Reset seed data is the one gated tile, and this overload leaves it out.
		Assert.DoesNotContain("Reset seed data", titles);
		Assert.DoesNotContain("Debug Pipelines", titles);
		Assert.Contains("Pipeline dashboard", titles);
		Assert.Contains("Transactions", titles);
		Assert.Contains("Replay", titles);
		// Retired together: the requests page is per window and reached from the windows table.
		Assert.DoesNotContain("Amendment requests", titles);
		Assert.DoesNotContain("Uncommitted requests", titles);
		// Manage windows is a top-level link. The Window administration group is gone, because
		// it held that one tile only.
		Assert.DoesNotContain("Window administration", titles);
		Assert.Contains("Manage windows", titles);
		Assert.Contains("View logs", titles);
		// A new window is started from the button on Manage windows, not from the nav. The
		// new-window section key still gates the create steps.
		Assert.DoesNotContain("Create new window", titles);
		Assert.Contains("Notifications", titles);
		Assert.Contains("Email templates", titles);
		Assert.Contains("Mailing lists", titles);
		Assert.Contains("Email rules", titles);
		Assert.Contains("Statistics", titles);
		Assert.Contains("Send history", titles);
	}

	// --- SendHistoryTile_SitsUnderNotifications_AndLinksToTheSendHistory ---

	[Fact]
	public void SendHistoryTile_SitsUnderNotifications_AndLinksToTheSendHistory()
	{
		var services = new ServiceCollection();
		services.AddAdminNavEntries(includeSampleSearchData: true);

		using var provider = services.BuildServiceProvider();
		var entry = provider.GetServices<IAdminNavEntry>().Single(e => e.Key == AdminNavKeys.NotificationSends);

		Assert.Equal(AdminNavKeys.NotificationsGroup, entry.ParentKey);
		Assert.Equal("/admin/notifications/sends", entry.Url);
		Assert.Equal(50, entry.Order);
		Assert.True(entry.Enabled);
	}

	// --- EmailLogTile_SitsUnderNotifications_AndLinksToTheEmailLog ---

	[Fact]
	public void EmailLogTile_SitsUnderNotifications_AndLinksToTheEmailLog()
	{
		var services = new ServiceCollection();
		services.AddAdminNavEntries(includeSampleSearchData: true);

		using var provider = services.BuildServiceProvider();
		var entry = provider.GetServices<IAdminNavEntry>().Single(e => e.Key == AdminNavKeys.EmailLog);

		Assert.Equal(AdminNavKeys.NotificationsGroup, entry.ParentKey);
		Assert.Equal("Email log", entry.Title);
		Assert.Equal("/admin/notifications/email-log", entry.Url);
		Assert.Equal(55, entry.Order);
		Assert.True(entry.Enabled);
	}

	// --- NotificationsGroup_ChildrenAreInTheirIntendedOrder ---

	[Fact]
	public void NotificationsGroup_ChildrenAreInTheirIntendedOrder()
	{
		var services = new ServiceCollection();
		services.AddAdminNavEntries(includeSampleSearchData: true);

		using var provider = services.BuildServiceProvider();
		var children = provider.GetServices<IAdminNavEntry>()
			.Where(e => e.ParentKey == AdminNavKeys.NotificationsGroup)
			.OrderBy(e => e.Order)
			.Select(e => e.Title)
			.ToList();

		Assert.Equal(
			["Statistics", "Email templates", "Mailing lists", "Subscribers", "Email rules", "Send history", "Email log", "Email settings"],
			children);
	}

	// --- NotificationsGroup_IsATopLevelContainer ---

	[Fact]
	public void NotificationsGroup_IsATopLevelContainer()
	{
		var services = new ServiceCollection();
		services.AddAdminNavEntries(includeSampleSearchData: true);

		using var provider = services.BuildServiceProvider();
		var entry = provider.GetServices<IAdminNavEntry>().Single(e => e.Key == AdminNavKeys.NotificationsGroup);

		Assert.Null(entry.ParentKey);
		Assert.Equal(string.Empty, entry.Url);
		Assert.Equal(15, entry.Order);
		Assert.True(entry.Enabled);
	}

	// --- EmailTemplatesEntry_SitsUnderNotifications ---

	[Fact]
	public void EmailTemplatesEntry_SitsUnderNotifications()
	{
		var services = new ServiceCollection();
		services.AddAdminNavEntries(includeSampleSearchData: true);

		using var provider = services.BuildServiceProvider();
		var entry = provider.GetServices<IAdminNavEntry>().Single(e => e.Key == AdminNavKeys.NotificationTemplates);

		Assert.Equal(AdminNavKeys.NotificationsGroup, entry.ParentKey);
		Assert.Equal("/admin/notifications/templates", entry.Url);
		Assert.Equal(20, entry.Order);
		Assert.True(entry.Enabled);
	}

	// --- MailingListsTile_SitsUnderNotifications_AndLinksToTheListIndex ---

	[Fact]
	public void MailingListsTile_SitsUnderNotifications_AndLinksToTheListIndex()
	{
		var services = new ServiceCollection();
		services.AddAdminNavEntries(includeSampleSearchData: true);

		using var provider = services.BuildServiceProvider();
		var entry = provider.GetServices<IAdminNavEntry>().Single(e => e.Key == AdminNavKeys.MailingLists);

		Assert.Equal(AdminNavKeys.NotificationsGroup, entry.ParentKey);
		Assert.Equal("/admin/notifications/lists", entry.Url);
		Assert.Equal(30, entry.Order);
		Assert.True(entry.Enabled);
	}

	// --- SubscribersTile_SitsUnderNotifications_AndLinksToTheSearch ---

	[Fact]
	public void SubscribersTile_SitsUnderNotifications_AndLinksToTheSearch()
	{
		var services = new ServiceCollection();
		services.AddAdminNavEntries(includeSampleSearchData: true);

		using var provider = services.BuildServiceProvider();
		var entry = provider.GetServices<IAdminNavEntry>().Single(e => e.Key == AdminNavKeys.Subscribers);

		Assert.Equal(AdminNavKeys.NotificationsGroup, entry.ParentKey);
		Assert.Equal("/admin/notifications/subscribers", entry.Url);
		Assert.Equal(35, entry.Order);
		Assert.True(entry.Enabled);
	}

	// --- EmailRulesTile_SitsUnderNotifications_AndLinksToTheRulesIndex ---

	[Fact]
	public void EmailRulesTile_SitsUnderNotifications_AndLinksToTheRulesIndex()
	{
		var services = new ServiceCollection();
		services.AddAdminNavEntries(includeSampleSearchData: true);

		using var provider = services.BuildServiceProvider();
		var entry = provider.GetServices<IAdminNavEntry>().Single(e => e.Key == AdminNavKeys.NotificationRules);

		Assert.Equal(AdminNavKeys.NotificationsGroup, entry.ParentKey);
		Assert.Equal("/admin/notifications/rules", entry.Url);
		Assert.Equal(40, entry.Order);
		Assert.True(entry.Enabled);
	}

	// --- Tiles_Within_Each_Group_Have_Distinct_Orders_Per_UI_Spec ---

	[Fact]
	public void Tiles_Within_Each_Group_Have_Distinct_Orders_Per_UI_Spec()
	{
		var services = new ServiceCollection();
		services.AddAdminNavEntries(includeSampleSearchData: true);

		using var provider = services.BuildServiceProvider();
		var entries = provider.GetServices<IAdminNavEntry>().ToList();

		var cmsOrders = entries
			.Where(e => e.ParentKey == "cms-admin")
			.Select(e => e.Order)
			.OrderBy(o => o)
			.ToArray();

		var systemOrders = entries
			.Where(e => e.ParentKey == "system-admin")
			.Select(e => e.Order)
			.OrderBy(o => o)
			.ToArray();

		// CMS admin loses the messages-inbox tile (moved to the Messages group) AND the
		// seed-sample-pages tile (moved to the new Test data sub-group under System admin),
		// leaving five children; the Home page banners tile (#566) adds 25, giving six.
		Assert.Equal(new[] { 10, 20, 25, 30, 40, 60 }, cmsOrders);
		// System administration now has six direct children: the Rules Engine sub-group (10),
		// System settings (20), Application logs (25), Site CSS and JavaScript (27),
		// Role settings (30), Test data (40).
		// The pipeline tiles nest one level deeper under Rules Engine; the seed-sample-*
		// tiles nest one level deeper under Test data.
		Assert.Equal(new[] { 10, 20, 25, 27, 30, 40 }, systemOrders);

		var rulesEngineGroupOrders = entries
			.Where(e => e.ParentKey == "rules-engine-group")
			.Select(e => e.Order)
			.OrderBy(o => o)
			.ToArray();
		Assert.Equal(new[] { 10, 20, 30 }, rulesEngineGroupOrders);

		// Rules Engine > Queues now has two children: the RulesEngine queue (10) and the
		// Zendesk queue (20). The dead-letter queue tile moved up to the Messages group.
		var queueOrders = entries
			.Where(e => e.ParentKey == "rules-engine")
			.Select(e => e.Order)
			.OrderBy(o => o)
			.ToArray();
		Assert.Equal(new[] { 10, 20 }, queueOrders);

		// Messages group has exactly two children: Search feedback (10) and the dead-letter
		// queue (20). Same ordering the admin nav service registers them in.
		var messagesOrders = entries
			.Where(e => e.ParentKey == "messages-group")
			.Select(e => e.Order)
			.OrderBy(o => o)
			.ToArray();
		Assert.Equal(new[] { 10, 20 }, messagesOrders);

		// Notifications group has eight children: Statistics (10), Email templates (20),
		// Mailing lists (30), Subscribers (35), Email rules (40), Send history (50), Email log (55)
		// and Email settings (60).
		var notificationsOrders = entries
			.Where(e => e.ParentKey == AdminNavKeys.NotificationsGroup)
			.Select(e => e.Order)
			.OrderBy(o => o)
			.ToArray();
		Assert.Equal(new[] { 10, 20, 30, 35, 40, 50, 55, 60 }, notificationsOrders);
	}

	// --- DeletedPages_Tile_Links_To_Admin_Route ---

	[Fact]
	public void DeletedPages_Tile_Links_To_Admin_Route()
	{
		var services = new ServiceCollection();
		services.AddAdminNavEntries(includeSampleSearchData: true);

		using var provider = services.BuildServiceProvider();
		var entry = provider.GetServices<IAdminNavEntry>()
			.Single(e => e.Key == "deleted-pages");

		Assert.Equal("/admin/pages/deleted", entry.Url);
		Assert.True(entry.Enabled);
	}

	// --- SeedSamplePages_Tile_Has_PostHttpMethod_And_Sits_Under_TestDataGroup ---

	[Fact]
	public void SeedSamplePages_Tile_Has_PostHttpMethod_And_Sits_Under_TestDataGroup()
	{
		var services = new ServiceCollection();
		services.AddAdminNavEntries(includeSampleSearchData: true);

		using var provider = services.BuildServiceProvider();
		var entry = provider.GetServices<IAdminNavEntry>()
			.Single(e => e.Key == "seed-sample-pages");

		// Renamed for the Test data group; ParentKey moved from CMS admin to the new
		// Test data sub-group so both seed tiles cluster together. Route stays put so
		// existing bookmarks + E2E seed calls (PlaywrightFixture.EnsureSamplePagesSeededAsync)
		// keep working.
		Assert.Equal("POST", entry.HttpMethod);
		Assert.Equal("test-data-group", entry.ParentKey);
		Assert.Equal("/admin/pages/sample-seed", entry.Url);
		Assert.Equal("Seed sample CMS pages", entry.Title);
		Assert.True(entry.Enabled);
	}

	// --- TestDataGroup_Is_SystemAdmin_Child_Container ---

	[Fact]
	public void TestDataGroup_Is_SystemAdmin_Child_Container()
	{
		var services = new ServiceCollection();
		services.AddAdminNavEntries(includeSampleSearchData: true);

		using var provider = services.BuildServiceProvider();
		var entry = provider.GetServices<IAdminNavEntry>()
			.Single(e => e.Key == "test-data-group");

		Assert.Equal("system-admin", entry.ParentKey);
		Assert.Equal("Test data", entry.Title);
		Assert.Equal(string.Empty, entry.Url);
		Assert.Equal(40, entry.Order);
		Assert.True(entry.Enabled);
	}

	// --- SeedSampleSearchData_Tile_Sits_Under_TestDataGroup_LinkingToTestDataSampleSearchData ---

	[Fact]
	public void SeedSampleSearchData_Tile_Sits_Under_TestDataGroup_LinkingToTestDataSampleSearchData()
	{
		var services = new ServiceCollection();
		services.AddAdminNavEntries(includeSampleSearchData: true);

		using var provider = services.BuildServiceProvider();
		var entry = provider.GetServices<IAdminNavEntry>()
			.Single(e => e.Key == "seed-sample-search-data");

		Assert.Equal("test-data-group", entry.ParentKey);
		Assert.Equal("Seed sample search data", entry.Title);
		Assert.Equal("/admin/test-data/sample-search-data", entry.Url);
		Assert.Equal("GET", entry.HttpMethod);
		Assert.True(entry.Enabled);
	}

	// --- TestDataGroup_Children_Have_Distinct_Orders ---

	[Fact]
	public void TestDataGroup_Children_Have_Distinct_Orders()
	{
		var services = new ServiceCollection();
		services.AddAdminNavEntries(includeSampleSearchData: true);

		using var provider = services.BuildServiceProvider();
		var testDataChildren = provider.GetServices<IAdminNavEntry>()
			.Where(e => e.ParentKey == "test-data-group")
			.OrderBy(e => e.Order)
			.Select(e => e.Key)
			.ToArray();

		Assert.Equal(new[] { "seed-sample-pages", "seed-sample-search-data" }, testDataChildren);
	}

	// --- SystemSettings_Tile_Is_Enabled_SystemAdmin_Child_LinkingToAdminSettings ---

	[Fact]
	public void SystemSettings_Tile_Is_Enabled_SystemAdmin_Child_LinkingToAdminSettings()
	{
		var services = new ServiceCollection();
		services.AddAdminNavEntries(includeSampleSearchData: true);

		using var provider = services.BuildServiceProvider();
		var entry = provider.GetServices<IAdminNavEntry>()
			.Single(e => e.Key == "system-settings");

		Assert.Equal("system-admin", entry.ParentKey);
		Assert.Equal("/admin/settings", entry.Url);
		Assert.Equal("System settings", entry.Title);
		Assert.Equal("GET", entry.HttpMethod);
		Assert.True(entry.Enabled);
	}

	// --- DeadLetterQueue_Tile_Is_Enabled_MessagesGroup_Child_LinkingToDlq ---

	[Fact]
	public void DeadLetterQueue_Tile_Is_Enabled_MessagesGroup_Child_LinkingToDlq()
	{
		var services = new ServiceCollection();
		services.AddAdminNavEntries(includeSampleSearchData: true);

		using var provider = services.BuildServiceProvider();
		var entry = provider.GetServices<IAdminNavEntry>()
			.Single(e => e.Key == "dead-letter-queue");

		Assert.Equal("messages-group", entry.ParentKey);
		Assert.Equal("/admin/queues/dlq", entry.Url);
		Assert.Equal("Dead Letter Queue", entry.Title);
		Assert.Equal("GET", entry.HttpMethod);
		Assert.Equal(20, entry.Order);
		Assert.True(entry.Enabled);
	}

	// --- MessagesInbox_Tile_Is_Enabled_MessagesGroup_Child_TitledSearchFeedback ---

	[Fact]
	public void MessagesInbox_Tile_Is_Enabled_MessagesGroup_Child_TitledSearchFeedback()
	{
		var services = new ServiceCollection();
		services.AddAdminNavEntries(includeSampleSearchData: true);

		using var provider = services.BuildServiceProvider();
		var entry = provider.GetServices<IAdminNavEntry>()
			.Single(e => e.Key == "messages-inbox");

		Assert.Equal("messages-group", entry.ParentKey);
		Assert.Equal("/admin/Messages/Inbox", entry.Url);
		Assert.Equal("Search feedback", entry.Title);
		Assert.Equal("GET", entry.HttpMethod);
		Assert.Equal(10, entry.Order);
		Assert.True(entry.Enabled);
	}

	// --- MessagesGroup_Is_Root_Level_Group_Titled_Messages ---

	[Fact]
	public void MessagesGroup_Is_Root_Level_Group_Titled_Messages()
	{
		var services = new ServiceCollection();
		services.AddAdminNavEntries(includeSampleSearchData: true);

		using var provider = services.BuildServiceProvider();
		var entry = provider.GetServices<IAdminNavEntry>()
			.Single(e => e.Key == "messages-group");

		Assert.Null(entry.ParentKey);
		Assert.Equal("Messages", entry.Title);
		Assert.Equal("/admin/Messages", entry.Url);
		Assert.True(entry.Enabled);
	}

	// --- RulesConfig_Tile_Is_Enabled_SystemAdmin_Child_LinkingToAdminRules ---

	[Fact]
	public void RulesConfig_Tile_Is_Enabled_SystemAdmin_Child_LinkingToAdminRules()
	{
		var services = new ServiceCollection();
		services.AddAdminNavEntries(includeSampleSearchData: true);

		using var provider = services.BuildServiceProvider();
		var entry = provider.GetServices<IAdminNavEntry>()
			.Single(e => e.Key == "rules-config");

		Assert.Equal("rules-engine-group", entry.ParentKey);
		Assert.Equal("/admin/rules", entry.Url);
		Assert.Equal("GET", entry.HttpMethod);
		Assert.Equal(30, entry.Order);
		Assert.True(entry.Enabled);
	}

	// --- EgressRuns_Tile_Is_Enabled_EgressGroup_Child_Order_20_LinkingToTheRunsHistory ---

	[Fact]
	public void EgressRuns_Tile_Is_Enabled_EgressGroup_Child_Order_20_LinkingToTheRunsHistory()
	{
		var services = new ServiceCollection();
		services.AddAdminNavEntries(includeSampleSearchData: true);

		using var provider = services.BuildServiceProvider();
		var entry = provider.GetServices<IAdminNavEntry>()
			.Single(e => e.Key == AdminNavKeys.EgressRuns);

		Assert.Equal(AdminNavKeys.EgressGroup, entry.ParentKey);
		Assert.Equal("Egress runs", entry.Title);
		Assert.Equal("/admin/egress/runs", entry.Url);
		Assert.Equal("GET", entry.HttpMethod);
		Assert.Equal(20, entry.Order);
		Assert.True(entry.Enabled);
	}
}
