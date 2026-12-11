using System.Security.Claims;
using DfE.CheckPerformanceData.Web.Authentication;
using DfE.CheckPerformanceData.Web.Controllers;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Authentication;

public sealed class DevImpersonationTicketBuilderTests
{
	// --- editor value yields a principal with the editor role ---

	[Fact]
	public void TryBuild_EditorValue_ReturnsTicketWithEditorRole()
	{
		var ticket = DevImpersonationTicketBuilder.TryBuild(DevImpersonationConstants.EditorValue);

		Assert.NotNull(ticket);
		Assert.True(ticket!.Principal.Identity?.IsAuthenticated);
		Assert.True(ticket.Principal.IsInRole(WikiConstants.EditorRole));
	}

	// --- user value yields an authenticated principal without the editor role ---

	[Fact]
	public void TryBuild_UserValue_ReturnsAuthenticatedTicketWithoutEditorRole()
	{
		var ticket = DevImpersonationTicketBuilder.TryBuild(DevImpersonationConstants.UserValue);

		Assert.NotNull(ticket);
		Assert.True(ticket!.Principal.Identity?.IsAuthenticated);
		Assert.False(ticket.Principal.IsInRole(WikiConstants.EditorRole));
	}

	// --- unknown values produce no ticket so the scheme returns NoResult ---

	[Theory]
	[InlineData("")]
	[InlineData("editor;DROP TABLE")]
	[InlineData("EDITOR")]   // case-sensitive on purpose; the controller writes lowercase
	public void TryBuild_UnknownValue_ReturnsNull(string cookieValue)
	{
		var ticket = DevImpersonationTicketBuilder.TryBuild(cookieValue);

		Assert.Null(ticket);
	}

	// --- principal carries an authentication-scheme-tagged identity ---

	[Fact]
	public void TryBuild_TicketIdentityCarriesSchemeAsAuthenticationType()
	{
		var ticket = DevImpersonationTicketBuilder.TryBuild(DevImpersonationConstants.EditorValue);

		Assert.NotNull(ticket);
		var identity = Assert.IsType<ClaimsIdentity>(ticket!.Principal.Identity);
		Assert.Equal(DevImpersonationConstants.Scheme, identity.AuthenticationType);
	}

	// --- the independent value exists so journey conditions can be driven in a browser ---
	//
	// organisation_type_id "11" is what SchoolIsIndependentCondition (school.isIndependent)
	// reads, via CurrentUserService. Without a cookie value that produces it, the two independent-
	// related removal reasons (offered to opposite polarities) cannot be exercised end-to-end at
	// all: every browser session is a type "1" school. Dev-only — the scheme itself is registered
	// solely under !IsProduction() && Dev:ToolsEnabled.

	[Fact]
	public void TryBuild_IndependentValue_StampsIndependentOrganisationType()
	{
		var ticket = DevImpersonationTicketBuilder.TryBuild(DevImpersonationConstants.IndependentUserValue);

		Assert.NotNull(ticket);
		Assert.Equal("11", ticket!.Principal.FindFirst("organisation_type_id")?.Value);
	}

	[Fact]
	public void TryBuild_IndependentValue_CarriesEditorRole()
	{
		// Same privilege as the editor value — no new capability, only a different organisation type.
		var ticket = DevImpersonationTicketBuilder.TryBuild(DevImpersonationConstants.IndependentUserValue);

		Assert.NotNull(ticket);
		Assert.True(ticket!.Principal.IsInRole(WikiConstants.EditorRole));
	}

	[Fact]
	public void TryBuild_IndependentValue_ClaimsAbingdon()
	{
		// The independent session signs in as the seeded independent school Abingdon.
		// Its generated pupil names match Kingsmead's, so the journeys resolve the same pupils.
		var ticket = DevImpersonationTicketBuilder.TryBuild(DevImpersonationConstants.IndependentUserValue);

		Assert.NotNull(ticket);
		Assert.Equal("Abingdon School", ticket!.Principal.FindFirst("organisation_name")?.Value);
		Assert.Equal("123312", ticket.Principal.FindFirst("organisation_urn")?.Value);
		Assert.Equal("931/6095", ticket.Principal.FindFirst("organisation_laestab")?.Value);
	}

	[Fact]
	public void TryBuild_ExistingValues_KeepTheNonIndependentOrganisationType()
	{
		// Regression: only the new value changes type. The default E2E user stays a type "1"
		// school, so the seeded journey tests are unaffected.
		foreach (var value in new[]
		{
			DevImpersonationConstants.EditorValue,
			DevImpersonationConstants.UserValue,
			DevImpersonationConstants.AdminValue
		})
		{
			var ticket = DevImpersonationTicketBuilder.TryBuild(value);

			Assert.NotNull(ticket);
			Assert.Equal("1", ticket!.Principal.FindFirst("organisation_type_id")?.Value);
		}
	}

	// --- a replacement email address lets a developer receive the emails sent to "them" ---

	[Fact]
	public void TryBuild_WithoutAnEmailOverride_UsesTheSyntheticAddress()
	{
		var ticket = DevImpersonationTicketBuilder.TryBuild(DevImpersonationConstants.AdminValue);

		Assert.NotNull(ticket);
		Assert.Equal(DevImpersonationTicketBuilder.SyntheticEmailFor(DevImpersonationConstants.AdminValue), ticket!.Principal.FindFirst(ClaimTypes.Email)?.Value);
	}

	[Fact]
	public void TryBuild_WithAnEmailOverride_UsesItForTheEmailClaim()
	{
		var ticket = DevImpersonationTicketBuilder.TryBuild(DevImpersonationConstants.AdminValue, "Jo.Tester@Example.org");

		Assert.NotNull(ticket);
		Assert.Equal("jo.tester@example.org", ticket!.Principal.FindFirst(ClaimTypes.Email)?.Value);
	}

	[Theory]
	[InlineData("")]
	[InlineData("   ")]
	[InlineData("not-an-email")]
	[InlineData("Jo <jo@example.org>")]
	public void TryBuild_WithAnUnusableEmailOverride_KeepsTheSyntheticAddress(string emailOverride)
	{
		// The value arrives in a cookie, so anything that is not a bare address is ignored rather
		// than stamped onto the principal.
		var ticket = DevImpersonationTicketBuilder.TryBuild(DevImpersonationConstants.AdminValue, emailOverride);

		Assert.NotNull(ticket);
		Assert.Equal(DevImpersonationTicketBuilder.SyntheticEmailFor(DevImpersonationConstants.AdminValue), ticket!.Principal.FindFirst(ClaimTypes.Email)?.Value);
	}

	[Fact]
	public void TryBuild_WithAnEmailOverride_StillRejectsAnUnknownImpersonationValue()
	{
		Assert.Null(DevImpersonationTicketBuilder.TryBuild("EDITOR", "jo@example.org"));
	}

	// --- each role is its own person, so the notification service counts them separately ---

	private static readonly string[] AllRoles =
	[
		DevImpersonationConstants.EditorValue,
		DevImpersonationConstants.UserValue,
		DevImpersonationConstants.AdminValue,
		DevImpersonationConstants.IndependentUserValue
	];

	[Fact]
	public void TryBuild_EveryRole_HasItsOwnNameIdentifierAndEmail()
	{
		var ids = AllRoles
			.Select(r => DevImpersonationTicketBuilder.TryBuild(r)!.Principal.FindFirst(ClaimTypes.NameIdentifier)!.Value)
			.ToList();
		var emails = AllRoles
			.Select(r => DevImpersonationTicketBuilder.TryBuild(r)!.Principal.FindFirst(ClaimTypes.Email)!.Value)
			.ToList();

		Assert.Equal(AllRoles.Length, ids.Distinct().Count());
		Assert.Equal(AllRoles.Length, emails.Distinct().Count());
	}

	[Fact]
	public void TryBuild_AdminAndEditor_AreDifferentSubscribers()
	{
		var admin = DevImpersonationTicketBuilder.TryBuild(DevImpersonationConstants.AdminValue)!.Principal;
		var editor = DevImpersonationTicketBuilder.TryBuild(DevImpersonationConstants.EditorValue)!.Principal;

		Assert.NotEqual(admin.FindFirst(ClaimTypes.NameIdentifier)!.Value, editor.FindFirst(ClaimTypes.NameIdentifier)!.Value);
		Assert.Equal("dev-impersonation-admin@dev.test", admin.FindFirst(ClaimTypes.Email)!.Value);
		Assert.Equal("dev-impersonation-editor@dev.test", editor.FindFirst(ClaimTypes.Email)!.Value);
	}

	[Fact]
	public void TryBuild_SameRoleTwice_GivesTheSameIdentity()
	{
		var first = DevImpersonationTicketBuilder.TryBuild(DevImpersonationConstants.AdminValue)!.Principal;
		var second = DevImpersonationTicketBuilder.TryBuild(DevImpersonationConstants.AdminValue)!.Principal;

		Assert.Equal(first.FindFirst(ClaimTypes.NameIdentifier)!.Value, second.FindFirst(ClaimTypes.NameIdentifier)!.Value);
		Assert.Equal(first.FindFirst(ClaimTypes.Email)!.Value, second.FindFirst(ClaimTypes.Email)!.Value);
	}

	[Fact]
	public void TryBuild_EmailOverride_StillWinsForEveryRole_ButTheIdentityStaysPerRole()
	{
		foreach (var role in AllRoles)
		{
			var plain = DevImpersonationTicketBuilder.TryBuild(role)!.Principal;
			var overridden = DevImpersonationTicketBuilder.TryBuild(role, "jo@example.org")!.Principal;

			Assert.Equal("jo@example.org", overridden.FindFirst(ClaimTypes.Email)!.Value);
			Assert.Equal(plain.FindFirst(ClaimTypes.NameIdentifier)!.Value, overridden.FindFirst(ClaimTypes.NameIdentifier)!.Value);
		}
	}

	[Fact]
	public void SyntheticEmailFor_ReturnsTheRolesOwnAddress_AndTheUserAddressForAnythingElse()
	{
		Assert.Equal("dev-impersonation-admin@dev.test",
			DevImpersonationTicketBuilder.SyntheticEmailFor(DevImpersonationConstants.AdminValue));
		Assert.Equal(DevImpersonationTicketBuilder.SyntheticEmail,
			DevImpersonationTicketBuilder.SyntheticEmailFor(DevImpersonationConstants.UserValue));
		Assert.Equal(DevImpersonationTicketBuilder.SyntheticEmail, DevImpersonationTicketBuilder.SyntheticEmailFor(null));
		Assert.Equal(DevImpersonationTicketBuilder.SyntheticEmail, DevImpersonationTicketBuilder.SyntheticEmailFor("nonsense"));
	}
}
