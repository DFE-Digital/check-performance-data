using System.Reflection;
using System.Security.Claims;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Web.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;
using DfE.CheckPerformanceData.Web.Controllers;
using DfE.CheckPerformanceData.Web.Controllers.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Controllers;

public sealed class AdminControllerTests
{
	// --- AdminRole_Const_Has_Exact_Cypmd_Admin_Value ---

	[Fact]
	public void AdminRole_Const_Has_Exact_Cypmd_Admin_Value()
	{
		// Typo-failure surface: literal string assertion catches a typo in the constant.
		// Don't reference WikiConstants.AdminRole on both sides — pin the literal.
		Assert.Equal("cypmd_admin", WikiConstants.AdminRole);
	}

	// --- Controller_Gated_By_AllowAnyGrantedSection ---

	[Fact]
	public void Controller_Gated_By_AllowAnyGrantedSection()
	{
		// The landing is not tied to a specific section grant — anyone with at least one
		// grant reaches it, and the sidebar then hides sections their role does not have.
		// The gate lives at the class level so every future action on the controller inherits it.
		var gate = typeof(AdminController).GetCustomAttribute<RequireAdminSectionAttribute>();
		Assert.NotNull(gate);
		Assert.True(gate!.AllowAnyGrantedSection);
		Assert.Null(gate.SectionKey);
	}

	// --- Index_Action_Has_HttpGet_Admin_Route ---

	[Fact]
	public void Index_Action_Has_HttpGet_Admin_Route()
	{
		var indexMethod = typeof(AdminController).GetMethod("Index");
		Assert.NotNull(indexMethod);

		var httpGet = indexMethod!.GetCustomAttribute<HttpGetAttribute>();
		Assert.NotNull(httpGet);
		Assert.Equal("admin", httpGet!.Template);
	}

	// --- Index_Returns_AdminLandingViewModel_As_Forest_Sorted_By_Order ---

	[Fact]
	public async Task Index_Returns_AdminLandingViewModel_As_Forest_Sorted_By_Order()
	{
		// Two groups, two children each. Children intentionally out of Order to verify
		// per-group sorting. Leaves carry a Url because the landing applies the sidebar's grant
		// filter, which drops a container whose descendants are not navigable pages. Groups intentionally out of Order in the list to verify
		// top-level sorting. The landing page now uses the recursive forest model.
		var groupA = StubEntry(key: "cms-admin", parentKey: null, order: 10, title: "CMS administration");
		var groupAChildHigh = StubEntry(key: "child-a-hi", parentKey: "cms-admin", order: 20, title: "Child A2", url: "/admin/a2");
		var groupAChildLow = StubEntry(key: "child-a-lo", parentKey: "cms-admin", order: 10, title: "Child A1", url: "/admin/a1");

		var groupB = StubEntry(key: "system-admin", parentKey: null, order: 20, title: "System administration");
		var groupBChildHigh = StubEntry(key: "child-b-hi", parentKey: "system-admin", order: 20, title: "Child B2", url: "/admin/b2");
		var groupBChildLow = StubEntry(key: "child-b-lo", parentKey: "system-admin", order: 10, title: "Child B1", url: "/admin/b1");

		var entries = new List<IAdminNavEntry>
		{
			groupB, groupAChildHigh, groupA, groupBChildLow, groupAChildLow, groupBChildHigh
		};

		var sut = AllowAll(entries);

		var result = await sut.Index();

		var view = Assert.IsType<ViewResult>(result);
		var model = Assert.IsType<AdminLandingViewModel>(view.Model);

		Assert.Equal(2, model.Roots.Count);
		Assert.Equal("cms-admin", model.Roots[0].Entry.Key);
		Assert.Equal("system-admin", model.Roots[1].Entry.Key);

		Assert.Collection(
			model.Roots[0].Children,
			c => Assert.Equal(10, c.Entry.Order),
			c => Assert.Equal(20, c.Entry.Order));

		Assert.Collection(
			model.Roots[1].Children,
			c => Assert.Equal(10, c.Entry.Order),
			c => Assert.Equal(20, c.Entry.Order));
	}

	// --- Index_Nests_Empty_Url_Container_With_Its_Child_Links ---

	[Fact]
	public async Task Index_Nests_Empty_Url_Container_With_Its_Child_Links()
	{
		// Regression: the "Rules Engine" sub-group is a container with an empty Url whose children
		// are the real pages. The landing model must expose the container WITH its children nested,
		// so the view can render the children as working links instead of rendering the container
		// itself as a dead <a href="">.
		var group = StubEntry(key: "system-admin", parentKey: null, order: 10,
			title: "System administration");
		var container = StubEntry(key: "rules-engine-group", parentKey: "system-admin", order: 10,
			title: "Rules Engine", url: "", enabled: true);
		var page = StubEntry(key: "rules-config", parentKey: "rules-engine-group", order: 30,
			title: "Rules Engine configuration", url: "/admin/rules", enabled: true);

		var sut = AllowAll(new List<IAdminNavEntry> { group, container, page });

		var result = await sut.Index();

		var model = Assert.IsType<AdminLandingViewModel>(Assert.IsType<ViewResult>(result).Model);

		var systemAdmin = Assert.Single(model.Roots);
		var containerNode = Assert.Single(systemAdmin.Children);
		Assert.Equal("rules-engine-group", containerNode.Entry.Key);
		Assert.Empty(containerNode.Entry.Url);

		var pageNode = Assert.Single(containerNode.Children);
		Assert.Equal("/admin/rules", pageNode.Entry.Url);
	}

	// --- Index_Hides_Tiles_The_Users_Roles_Are_Not_Granted ---

	[Fact]
	public async Task Index_Hides_Tiles_The_Users_Roles_Are_Not_Granted()
	{
		// The landing must apply the same grant filter as the sidebar. It once rendered the
		// full forest, so an editor-only user was shown a Manage windows tile that led straight
		// to pages their role was never granted.
		var group = StubEntry(key: "window-admin", parentKey: null, order: 10, title: "Window administration");
		var granted = StubEntry(key: "new-window", parentKey: "window-admin", order: 10,
			title: "New window", url: "/admin/windows/create-checking-window", enabled: true);
		var denied = StubEntry(key: "manage-window", parentKey: "window-admin", order: 20,
			title: "Manage windows", url: "/admin/windows", enabled: true);

		var policy = Substitute.For<IAdminAccessPolicy>();
		policy.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), "new-window").Returns(true);
		policy.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), "manage-window").Returns(false);

		var sut = new AdminController(new List<IAdminNavEntry> { group, granted, denied }, policy);
		sut.ControllerContext = new ControllerContext
		{
			HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) }
		};

		var result = await sut.Index();

		var model = Assert.IsType<AdminLandingViewModel>(Assert.IsType<ViewResult>(result).Model);
		var root = Assert.Single(model.Roots);
		var tile = Assert.Single(root.Children);
		Assert.Equal("new-window", tile.Entry.Key);
	}

	// --- EmailTemplates_AppearsOnlyForAGrantedRole ---

	[Fact]
	public async Task EmailTemplates_AppearsOnlyForAGrantedRole()
	{
		var group = StubEntry(key: "notifications-group", parentKey: null, order: 15, title: "Notifications");
		var templates = StubEntry(key: "notification-templates", parentKey: "notifications-group", order: 20,
			title: "Email templates", url: "/admin/notifications/templates", enabled: true);

		var granted = Substitute.For<IAdminAccessPolicy>();
		granted.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), "notification-templates").Returns(true);
		var grantedSut = new AdminController(new List<IAdminNavEntry> { group, templates }, granted)
		{
			ControllerContext = new ControllerContext
			{
				HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) }
			}
		};
		var grantedModel = Assert.IsType<AdminLandingViewModel>(
			Assert.IsType<ViewResult>(await grantedSut.Index()).Model);
		var grantedRoot = Assert.Single(grantedModel.Roots);
		Assert.Equal("notifications-group", grantedRoot.Entry.Key);
		Assert.Single(grantedRoot.Children);

		var denied = Substitute.For<IAdminAccessPolicy>();
		denied.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), "notification-templates").Returns(false);
		var deniedSut = new AdminController(new List<IAdminNavEntry> { group, templates }, denied)
		{
			ControllerContext = new ControllerContext
			{
				HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) }
			}
		};
		var deniedModel = Assert.IsType<AdminLandingViewModel>(
			Assert.IsType<ViewResult>(await deniedSut.Index()).Model);
		Assert.Empty(deniedModel.Roots);
	}

	private static AdminController AllowAll(IEnumerable<IAdminNavEntry> entries)
	{
		var policy = Substitute.For<IAdminAccessPolicy>();
		policy.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<string>()).Returns(true);
		return new AdminController(entries, policy)
		{
			ControllerContext = new ControllerContext
			{
				HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) }
			}
		};
	}

	private static IAdminNavEntry StubEntry(
		string key,
		string? parentKey,
		int order,
		string title,
		string description = "d",
		string url = "",
		bool enabled = false,
		string httpMethod = "GET")
	{
		var entry = Substitute.For<IAdminNavEntry>();
		entry.Key.Returns(key);
		entry.ParentKey.Returns(parentKey);
		entry.Order.Returns(order);
		entry.Title.Returns(title);
		entry.Description.Returns(description);
		entry.Url.Returns(url);
		entry.Enabled.Returns(enabled);
		entry.HttpMethod.Returns(httpMethod);
		return entry;
	}
}
