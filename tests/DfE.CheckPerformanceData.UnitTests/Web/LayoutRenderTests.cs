namespace DfE.CheckPerformanceData.Application.UnitTests.Web;

// Static Razor-source assertions for Views/Shared/_Layout.cshtml — specifically the
// sign-in / sign-out cluster. Pattern
// mirrors SearchViewRenderTests: read the .cshtml as text and assert on the source.
// This keeps the suite hostless (no MVC test harness, no new NuGet) while still
// catching the most likely regressions — accidental removal of a branch, wrong 
// endpoint URL, or the dev dropdown leaking into production-rendered output.
//
// Behaviour each test pins:
//   - Anonymous nav shows "Sign in" + caret dropdown (non-prod only)
//   - Real DfE auth flips text to "Sign out", with no name; only impersonation adds a suffix
//   - Sign-out target comes from SignOutLink (see SignOutLinkTests)
//   - hasRealDfeAuth uses "any non-impersonation identity" — not a hard-coded "Cookies"
//     scheme match (the regression where DfE Sign-In auth wasn't detected)
public sealed class LayoutRenderTests
{
	private static string ReadLayout()
	{
		// Use the .cs file's path via CallerFilePath rather than AppContext.BaseDirectory
		// so the test works regardless of where the test binary is dropped (in-tree
		// bin/Debug/... or out-of-tree via `dotnet test -o ...`). That .cs file lives at
		// {repo}/tests/DfE.CheckPerformanceData.UnitTests/Web/LayoutRenderTests.cs, so
		// the repo root is three levels up; the layout sits under src/.../Views/Shared.
		var thisFile = ThisFilePath();
		var repoRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", ".."));
		var layout = Path.Combine(repoRoot, "src", "DfE.CheckPerformanceData.Web", "Views", "Shared", "_Layout.cshtml");
		return File.ReadAllText(layout);
	}

	private static string ThisFilePath([System.Runtime.CompilerServices.CallerFilePath] string path = "")
		=> path;

	[Fact]
	public void Layout_HasRealDfeAuth_DoesNotHardcodeCookieScheme()
	{
		// Regression: previously compared AuthenticationType == CookieAuthenticationDefaults.AuthenticationScheme,
		// which is "Cookies". DfE Sign-In's pipeline adds an enrichment identity ("DfeSignIn")
		// and the primary identity's AuthenticationType can be either, so the equality
		// check missed the real-auth case. Current logic must check "any authenticated
		// non-impersonation identity".
		var view = ReadLayout();
		Assert.DoesNotContain("CookieAuthenticationDefaults.AuthenticationScheme", view);
		Assert.Contains("User.Identities.Any", view);
		Assert.Contains("DevImpersonationConstants.Scheme", view);
	}

	// #931: the Admin link shows to each admin role. Search for a school shows to a role that the
	// grid lets use it. Neither shows while an admin views as a school.
	[Fact]
	public void Layout_ServiceNavigation_ShowsAdminLinksByRoleAndGrid()
	{
		var view = ReadLayout();
		Assert.Contains("var showAdminLink = !Impersonation.IsImpersonating && DfE.CheckPerformanceData.Application.Admin.AdminRoles.IsAdmin(User);", view);
		Assert.Contains("var showSearchForASchoolLink = !Impersonation.IsImpersonating && await ImpersonationAccess.CanAccessAsync(User);", view);
		Assert.Contains("href=\"/admin/impersonation\">Search for a school</a>", view);
	}

	[Fact]
	public void Layout_DetectsEditorImpersonationByCookieValue()
	{
		var view = ReadLayout();
		// Pins the cookie-name + EditorValue comparison so a refactor of either constant
		// rename trips a test instead of silently breaking the nav.
		Assert.Contains("DevImpersonationConstants.CookieName", view);
		Assert.Contains("DevImpersonationConstants.EditorValue", view);
	}

	[Fact]
	public void Layout_SignOutHref_ComesFromSignOutLink()
	{
		// AB#298317: the real-auth vs impersonation decision moved into SignOutLink so Check your
		// pupil data can sign a school out the same way. SignOutLinkTests pins the two targets.
		var view = ReadLayout();
		Assert.Contains("SignOutLink.For(Context, Url)", view);
		Assert.DoesNotContain("Url.Action(\"DfeSignOut\", \"Account\")", view);
	}

	[Fact]
	public void Layout_SignOutHref_ForImpersonationOnly_ClearsCookie()
	{
		// Regression: sign-out for impersonation-only used to point at /dev/impersonate/user,
		// which kept a synthetic "Dev impersonation user" principal authenticated. The decision now
		// lives in SignOutLink; the layout must not reintroduce its own fallback.
		var view = ReadLayout();
		Assert.DoesNotContain(": \"/dev/impersonate/user\"", view);
		Assert.DoesNotContain(": \"/dev/impersonate/clear\"", view);
	}

	[Fact]
	public void Layout_SignOutLabel_IncludesImpersonatingSuffix()
	{
		var view = ReadLayout();
		// Editor cookie → "impersonating CMS editor"; admin cookie → "impersonating CMS administrator".
		// The suffixes are role-specific so a viewer can tell at a glance which synthetic
		// principal is in play.
		Assert.Contains("impersonating CMS editor", view);
		Assert.Contains("impersonating CMS administrator", view);
	}

	[Fact]
	public void Layout_SignInDropdown_GatedOnNonProduction()
	{
		// Pins the !IsProduction() guard so the dev sign-in menu can never
		// leak into prod-rendered output, even if other branch conditions evolve.
		var view = ReadLayout();
		Assert.Contains("!HostEnvironment.IsProduction()", view);
		Assert.Contains("showImpersonateDropdown", view);
	}

	// #931: one item for each admin role, each to that role's dev session sign-in.
	[Fact]
	public void Layout_SignInDropdown_ListsEachAdminRoleSession()
	{
		var view = ReadLayout();
		Assert.Contains("@foreach (var session in DevImpersonationConstants.AdminRoleSessions)", view);
		Assert.Contains("href=\"/dev/impersonate/session/@session.Slug\"", view);
		Assert.Contains(">As @session.Label</a>", view);
	}

	[Fact]
	public void Layout_SignInDropdown_HasCaretToggleAndPanel()
	{
		var view = ReadLayout();
		// Markup hooks the dropdown JS in site.js looks for.
		Assert.Contains("sign-in-nav-item__toggle", view);
		Assert.Contains("sign-in-dropdown-menu", view);
		Assert.Contains("aria-expanded=\"false\"", view);
		Assert.Contains("aria-controls=\"sign-in-dropdown-menu\"", view);
		// Tooltip text on each admin role menu item.
		Assert.Contains("Sign in with the @session.Label role only, for this session.", view);
	}

	[Fact]
	public void Layout_ServiceNavigation_LinksToGuidance()
	{
		// The help content lives under /guidance. AB#306103: the link opens in a new tab and
		// says so. GuidanceLinksViewSourceTests pins the new-tab attributes.
		var view = ReadLayout();

		Assert.Contains("href=\"/guidance\"", view);
		Assert.Contains(">Guidance (opens in new tab)</a>", view);
	}

	[Fact]
	public void Layout_ServiceNavigation_ListsHomeThenPupilsThenAmendmentRequestsThenGuidance()
	{
		// Home, then #627: "Pupils | Amendment requests | Guidance (opens in new tab)".
		var view = ReadLayout();

		// The three section links render through _ServiceNavItem, in this order.
		var home = view.IndexOf("<partial name=\"_ServiceNavItem\" model=\"homeItem\" />", StringComparison.Ordinal);
		var pupils = view.IndexOf("<partial name=\"_ServiceNavItem\" model=\"pupilsItem\" />", StringComparison.Ordinal);
		var amendments = view.IndexOf("<partial name=\"_ServiceNavItem\" model=\"amendmentRequestsItem\" />", StringComparison.Ordinal);
		var guidance = view.IndexOf(">Guidance (opens in new tab)</a>", StringComparison.Ordinal);

		Assert.True(home >= 0 && pupils >= 0 && amendments >= 0 && guidance >= 0);
		Assert.True(home < pupils, "Home must come before Pupils.");
		Assert.True(pupils < amendments, "Pupils must come before Amendment requests.");
		Assert.True(amendments < guidance, "Amendment requests must come before Guidance.");
	}

	[Fact]
	public void Layout_ServiceNavigation_StillReportsAsGdsServiceNavigation()
	{
		// We replaced the <govuk-service-navigation> tag helper with hand-rolled markup
		// to host the split-button. Pin the GDS-compatible classes and data-module so a
		// future "tidy" doesn't accidentally drop them and break GOV.UK Frontend JS init.
		var view = ReadLayout();
		Assert.Contains("data-module=\"govuk-service-navigation\"", view);
		Assert.Contains("govuk-service-navigation__list", view);
		Assert.Contains("govuk-service-navigation__item", view);
		Assert.Contains("govuk-service-navigation__link", view);
	}

	[Fact]
	public void Layout_ServiceNavigation_MarksTheActiveSection()
	{
		// #854: each section link takes its active state from the endpoint's [ServiceNavSection].
		var view = ReadLayout();

		Assert.Contains("ServiceNavigation.ActiveSection(Context)", view);
		Assert.Contains("\"Home\", ServiceNavSection.Home", view);
		Assert.Contains("navLearnerNoun.PluralCapitalised, ServiceNavSection.Pupils", view);
		Assert.Contains("\"Amendment requests\", ServiceNavSection.AmendmentRequests", view);
		Assert.Contains("\"Index\", \"LandingPage\"", view);
		Assert.Contains("\"Index\", \"CheckYourPupilData\"", view);
		Assert.Contains("\"Index\", \"AmendmentRequests\"", view);
	}
}
