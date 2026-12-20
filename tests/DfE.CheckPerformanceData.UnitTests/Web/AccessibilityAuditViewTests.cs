namespace DfE.CheckPerformanceData.Application.UnitTests.Web;

// Static Razor-source assertions for the fixes raised by the Zoonou accessibility audit
// (epic #384) and for other view-level accessibility defects fixed since. Same hostless
// pattern as LayoutRenderTests: read the .cshtml as text and assert on the source, so the
// suite needs no MVC test harness.
//
// Each fact names the ticket it pins. These are all defects that were found once and
// fixed once — the point of the test is that the markup cannot quietly regress, because
// nothing else in the build would notice a dropped attribute or a moved element.
public sealed class AccessibilityAuditViewTests
{
	private static string ThisFilePath([System.Runtime.CompilerServices.CallerFilePath] string path = "")
		=> path;

	private static string ReadView(params string[] viewPathSegments)
	{
		// Repo root is three levels up from tests/DfE.CheckPerformanceData.UnitTests/Web/.
		var repoRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFilePath())!, "..", "..", ".."));
		var segments = new[] { repoRoot, "src", "DfE.CheckPerformanceData.Web" }
			.Concat(viewPathSegments).ToArray();
		return File.ReadAllText(Path.Combine(segments));
	}

	private static string ReadCss()
	{
		var repoRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFilePath())!, "..", "..", ".."));
		return File.ReadAllText(Path.Combine(repoRoot, "src", "DfE.CheckPerformanceData.Web", "wwwroot", "css", "site.css"));
	}

	[Fact]
	public void CheckYourPupilData_ShowsJourneyOptionsDuringImpersonationPreview()
	{
		var view = ReadView("Views", "CheckYourPupilData", "Index.cshtml");

		Assert.Contains("@if (Model.OffersEnquiryOnly)", view);
		Assert.Contains("else if (Model.AvailableNextSteps.Count == 1)", view);
		Assert.Contains("else if (Model.AvailableNextSteps.Count > 1)", view);
		Assert.Contains("@if (!Impersonation.IsImpersonating)", view);
	}

	// ── #374 Page regions not identified with ARIA landmarks ──────────────────────────

	[Theory]
	[InlineData("_Layout.cshtml")]
	[InlineData("_AdminLayout.cshtml")]
	[InlineData("_ShareLayout.cshtml")]
	public void EveryLayout_WrapsItsMasthead_InABannerLandmark(string layout)
	{
		// The GOV.UK Frontend header component renders a plain <div>, so without this wrapper
		// the GOV.UK home link (and, on _Layout, the phase banner's feedback link) sit in no
		// landmark at all and are unreachable by landmark navigation.
		var view = ReadView("Views", "Shared", layout);

		Assert.Contains("<header role=\"banner\"", view);
		Assert.Contains("</header>", view);
		// The wrapper has to enclose the header component, not sit beside it.
		Assert.True(
			view.IndexOf("<header role=\"banner\"", StringComparison.Ordinal)
				< view.IndexOf("<partial name=\"_DfeHeader\"", StringComparison.Ordinal),
			$"{layout}: <header role=\"banner\"> must open before the _DfeHeader partial.");
	}

	[Theory]
	[InlineData("_Layout.cshtml")]
	[InlineData("_AdminLayout.cshtml")]
	[InlineData("_ShareLayout.cshtml")]
	public void EveryLayout_UsesTheDfeHeader(string layout)
	{
		// DfE Header (Rebrand): every layout shows the DfE logo, not the GOV.UK logotype.
		var view = ReadView("Views", "Shared", layout);

		Assert.Contains("<partial name=\"_DfeHeader\"", view);
		Assert.DoesNotContain("<govuk-header", view);
	}

	[Theory]
	[InlineData("_Layout.cshtml")]
	[InlineData("_AdminLayout.cshtml")]
	public void SignedInLayouts_PutTheSignInLinks_InTheDfeHeader(string layout)
	{
		// The sign in and sign out links sit on the right of the DfE header band, in their
		// own labelled <nav>. The service navigation row below holds no sign-in item.
		var view = ReadView("Views", "Shared", layout);

		Assert.Contains("<partial name=\"_DfeHeader\" model=\"accountNav(null)\" />", view);
		Assert.Contains("<nav class=\"app-header__account\" aria-label=\"Account\">", view);
		Assert.True(
			view.IndexOf("sign-in-nav-item", StringComparison.Ordinal)
				< view.IndexOf("class=\"govuk-service-navigation", StringComparison.Ordinal),
			$"{layout}: the sign-in cluster must come before the service navigation.");
	}

	[Fact]
	public void ShareLayout_HasNoSignInLinks()
	{
		// The share surface is anonymous. Its header shows the logo only.
		var view = ReadView("Views", "Shared", "_ShareLayout.cshtml");

		Assert.Contains("<partial name=\"_DfeHeader\" model=\"null\" />", view);
		Assert.DoesNotContain("accountNav", view);
		Assert.DoesNotContain("sign-in-nav-item", view);
	}

	// ── #854 Service navigation shows the current section ─────────────────────────────

	[Fact]
	public void ServiceNavItem_MarksOnlyTheActiveItem_WithAriaCurrentAndTheFallback()
	{
		// GOV.UK Frontend service navigation: the active item has the --active modifier,
		// aria-current ("page" on the link's own page, "true" elsewhere in the section) and a
		// <strong> fallback. An item that is not active has none of these.
		var view = ReadView("Views", "Shared", "_ServiceNavItem.cshtml");

		var elseBranch = view.IndexOf("\nelse", StringComparison.Ordinal);
		Assert.True(elseBranch > 0, "_ServiceNavItem must have an active branch and an inactive branch.");
		var active = view[..elseBranch];
		var inactive = view[elseBranch..];

		Assert.Contains("@if (Model.Active)", active);
		Assert.Contains("govuk-service-navigation__item govuk-service-navigation__item--active", active);
		Assert.Contains("aria-current=\"@(Model.CurrentPage ? \"page\" : \"true\")\"", active);
		Assert.Contains("<strong class=\"govuk-service-navigation__active-fallback\">@Model.Text</strong>", active);

		Assert.Contains("<li class=\"govuk-service-navigation__item\">", inactive);
		Assert.DoesNotContain("aria-current", inactive);
		Assert.DoesNotContain("--active", inactive);
		Assert.DoesNotContain("active-fallback", inactive);
	}

	[Fact]
	public void DfeHeader_LogoHasAltText()
	{
		// The logo image is the only content of the home link, so its alt text names the
		// department. Without it the link has no accessible name.
		var view = ReadView("Views", "Shared", "_DfeHeader.cshtml");

		Assert.Contains(
			"<img src=\"~/images/department-for-education_white.png\" alt=\"Department for Education\" class=\"govuk-header__logotype\" width=\"276\" height=\"30\">",
			view);
	}

	[Fact]
	public void MainLayout_PutsThePhaseBannerFeedbackLink_InsideTheBannerLandmark()
	{
		var view = ReadView("Views", "Shared", "_Layout.cshtml");

		var bannerOpen = view.IndexOf("<header role=\"banner\">", StringComparison.Ordinal);
		var bannerClose = view.IndexOf("</header>", StringComparison.Ordinal);
		var feedbackLink = view.IndexOf("href=\"/feedback-link\"", StringComparison.Ordinal);

		Assert.True(bannerOpen >= 0 && bannerClose > bannerOpen, "Layout must open and close a banner landmark.");
		Assert.InRange(feedbackLink, bannerOpen, bannerClose);
	}

	// ── #377 "Skip to main content" lands on the breadcrumb ───────────────────────────

	[Fact]
	public void ContentPage_RendersItsBreadcrumb_InTheLayoutSection_NotInline()
	{
		// Inside <main> the breadcrumb is the first thing the skip link reaches, which hands
		// the user straight back into repeated navigation. The layout renders the section
		// before <main>.
		var content = ReadView("Views", "Page", "Content.cshtml");
		var layout = ReadView("Views", "Shared", "_Layout.cshtml");

		Assert.Contains("@section Breadcrumbs {", content);
		Assert.Contains("RenderSection(\"Breadcrumbs\", required: false)", layout);

		// The section must be rendered outside <main>, which for this layout means inside the
		// Header section — after the banner landmark closes.
		var headerSectionStart = layout.IndexOf("@section Header {", StringComparison.Ordinal);
		var breadcrumbRender = layout.IndexOf("RenderSection(\"Breadcrumbs\"", StringComparison.Ordinal);
		var renderBody = layout.IndexOf("@RenderBody()", StringComparison.Ordinal);
		Assert.InRange(breadcrumbRender, headerSectionStart, renderBody);
	}

	[Fact]
	public void ContentPageSpacingRules_DoNotDependOnTheBreadcrumbSittingInsideMain()
	{
		// The breadcrumb renders outside <main>, so the spacing rules key off body:has(...) and
		// the .cpb-content wrapper.
		var css = ReadCss();
		var content = ReadView("Views", "Page", "Content.cshtml");

		Assert.Contains("body:has(.cpb-breadcrumbs) main.govuk-main-wrapper", css);
		Assert.Contains(".cpb-content > .govuk-grid-row:first-child", css);
		Assert.Contains("class=\"cpb-content\"", content);
	}

	// ── #378 / #385 "View" and "Delete" links are indistinguishable ───────────────────

	[Fact]
	public void AmendmentRequests_RowActionLinks_CarryHiddenPupilAndReferenceContext()
	{
		// Every row repeats the same words, so on their own these links are identical both to
		// anyone tabbing and to anyone listing the page's links.
		var view = ReadView("Views", "AmendmentRequests", "Index.cshtml");

		foreach (var label in new[] { ">Edit</a>", ">View</a>", ">Delete</a>" })
		{
			Assert.DoesNotContain(label, view);
		}

		// One suffix per action link: Edit + Delete on the drafts table, View + Delete on the
		// submitted table.
		var occurrences = view.Split("<span class=\"govuk-visually-hidden\"> request @row.ReferenceNumber for @row.PupilName</span>").Length - 1;
		Assert.Equal(4, occurrences);
	}

	// ── #975 Bulk submission confirmation page ─────────────────────────────────────────

	[Fact]
	public void BulkConfirmation_TitleMatchesItsHeading_InBothOutcomes_OnlySuccessGetsThePanel()
	{
		// The title and the <h1> hold the same words in both outcomes. The all-failed outcome
		// takes a plain heading: the green confirmation panel must not announce a failure, and
		// an all-failed batch sends no email.
		var view = ReadView("Views", "AmendmentRequests", "BulkConfirmation.cshtml");

		Assert.Contains("var anySubmitted = Model.ReferenceNumbers.Count > 0;", view);
		Assert.Contains(
			"ViewBag.Title = anySubmitted ? \"Data amendment requests submitted\" : \"Data amendment requests not submitted\";",
			view);
		Assert.Contains("<h1 class=\"govuk-panel__title\">@ViewBag.Title</h1>", view);
		Assert.Contains("<h1 class=\"govuk-heading-xl\">@ViewBag.Title</h1>", view);

		// The confirmation panel sits inside the anySubmitted branch, and the failures section
		// is a real heading over a real list.
		var branchStart = view.IndexOf("@if (anySubmitted)", StringComparison.Ordinal);
		var panel = view.IndexOf("govuk-panel--confirmation", StringComparison.Ordinal);
		Assert.True(branchStart >= 0 && panel > branchStart, "the confirmation panel must sit inside the anySubmitted branch");
		Assert.Contains("<h2 class=\"govuk-heading-m\">These requests could not be submitted</h2>", view);
		Assert.Contains("<ul class=\"govuk-list\">", view);
		Assert.DoesNotContain("href=\"#\"", view);
	}

	// ── #780 Zendesk ticket links on the admin requests page ─────────────────────────

	[Fact]
	public void AdminRequests_ZendeskLink_OpensSafelyInANewTab_AndNamesItsRequest()
	{
		// Every row has a link to a ticket, so each link names its request for screen readers.
		var view = ReadView("Views", "AdminRequests", "Index.cshtml");

		Assert.Contains("target=\"_blank\" rel=\"noopener noreferrer\"", view);
		Assert.Contains(
			"<span class=\"govuk-visually-hidden\">, Zendesk ticket for request @row.ReferenceNumber</span>",
			view);
	}

	// ── Admin Contact us messages pages ───────────────────────────────────────────────

	[Fact]
	public void ContactMessages_ZendeskLink_OpensSafelyInANewTab_AndNamesItsMessage()
	{
		var view = ReadView("Views", "Admin", "ContactMessages", "Index.cshtml");

		Assert.Contains("target=\"_blank\" rel=\"noopener noreferrer\"", view);
		Assert.Contains(
			"<span class=\"govuk-visually-hidden\">, Zendesk ticket for the message @row.Subject</span>",
			view);
	}

	[Fact]
	public void ContactMessageDetails_TitleMatchesItsHeading_AndEachFileLinkNamesItsMessage()
	{
		var view = ReadView("Views", "Admin", "ContactMessages", "Details.cshtml");

		Assert.Contains("ViewData[\"Title\"] = message.Subject;", view);
		Assert.Contains("<h1 class=\"govuk-heading-xl\">@message.Subject</h1>", view);
		Assert.Contains("@message.ZendeskTicketId (opens in new tab)</a>", view);
		Assert.Contains(
			"<span class=\"govuk-visually-hidden\">, attached to the message @message.Subject</span>",
			view);
	}

	// ── #882 Admin request details page ─────────────────────────────────────────────

	[Fact]
	public void AdminRequestDetails_TitleMatchesItsHeading()
	{
		var view = ReadView("Views", "AdminRequests", "Details.cshtml");

		Assert.Contains("ViewData[\"Title\"] = $\"Request {Model.ReferenceNumber}\";", view);
		Assert.Contains("<h1 class=\"govuk-heading-xl\">Request @Model.ReferenceNumber</h1>", view);
	}

	[Fact]
	public void AdminRequestDetails_EvidenceLinks_NameTheirRequest()
	{
		// A request can have several uploads, so each link names its request for screen readers.
		var view = ReadView("Views", "AdminRequests", "Details.cshtml");

		Assert.Contains(
			"<span class=\"govuk-visually-hidden\">, evidence for request @Model.ReferenceNumber</span>",
			view);
	}

	[Fact]
	public void AdminRequestJson_TitleMatchesItsHeading()
	{
		var view = ReadView("Views", "AdminRequests", "Json.cshtml");

		Assert.Contains("ViewData[\"Title\"] = $\"Request document for {Model.ReferenceNumber}\";", view);
		Assert.Contains("<h1 class=\"govuk-heading-xl\">Request document for @Model.ReferenceNumber</h1>", view);
	}

	[Fact]
	public void AdminRequests_ReferenceLinksToTheDetailsPage()
	{
		var view = ReadView("Views", "AdminRequests", "Index.cshtml");

		Assert.Contains("href=\"/admin/windows/@Model.WindowId/requests/@row.ReferenceNumber\"", view);
	}

	// ── #379 Repeated "Continue" buttons on the landing page ──────────────────────────

	[Fact]
	public void LandingPage_ContinueButton_NamesItsCheckingWindow()
	{
		var view = ReadView("Views", "LandingPage", "Index.cshtml");

		Assert.DoesNotContain(">\n                            Continue\n                        </a>", view.Replace("\r\n", "\n"));
		Assert.Contains("Continue<span class=\"govuk-visually-hidden\"> to @openWindow.Title</span>", view);
	}

	// ── #386 Decorative separators announced by VoiceOver ─────────────────────────────

	[Theory]
	[InlineData("Views/LandingPage/Index.cshtml")]
	[InlineData("Views/AmendmentRequests/Index.cshtml")]
	[InlineData("Views/Journey/_FileUpload.cshtml")]
	[InlineData("Views/Shared/ContentPages/Widgets/_Divider.cshtml")]
	public void DecorativeSectionBreaks_AreHiddenFromAssistiveTechnology(string relativePath)
	{
		// A visible <hr> maps to the separator role and is announced, even though these rules
		// are pure decoration — the headings around them already carry the structure.
		var view = ReadView(relativePath.Split('/'));

		foreach (var rule in FindVisibleSectionBreaks(view))
		{
			Assert.Contains("aria-hidden=\"true\"", rule);
		}
	}

	private static IEnumerable<string> FindVisibleSectionBreaks(string view)
	{
		var index = 0;
		while (true)
		{
			var start = view.IndexOf("<hr class=\"govuk-section-break", index, StringComparison.Ordinal);
			if (start < 0) yield break;
			var end = view.IndexOf('>', start);
			var rule = view[start..(end + 1)];
			index = end + 1;
			if (rule.Contains("govuk-section-break--visible", StringComparison.Ordinal)) yield return rule;
		}
	}

	// ── #383 Radios not announced by TalkBack ─────────────────────────────────────────

	[Theory]
	[InlineData("_Radio.cshtml")]
	[InlineData("_Checkbox.cshtml")]
	public void OptionGroups_DescribeTheirGroupHintAndError_OnTheFieldset(string partial)
	{
		// A hint or error rendered next to the group is announced only if the fieldset points
		// at it. The id list is built conditionally because a dangling aria-describedby
		// resolves to nothing and drops the whole description.
		var view = ReadView("Views", "Journey", partial);

		Assert.Contains("aria-describedby=\"@(describedBy.Length > 0 ? describedBy : null)\"", view);
		Assert.Contains("Model.Question.Hint is not null ? $\"{Model.FieldName}-hint\" : null", view);
		Assert.Contains("Model.HasError ? $\"{Model.FieldName}-error\" : null", view);
	}

	[Theory]
	[InlineData("_Radio.cshtml")]
	[InlineData("_Checkbox.cshtml")]
	public void OptionGroups_DescribeAnOptionsOwnHint_OnThatOptionsInput(string partial)
	{
		// Each option's SubLabel is rendered with an id that nothing referenced, so a per-option
		// hint was never announced. Built on the same condition as the element it names.
		var view = ReadView("Views", "Journey", partial);

		Assert.Contains("aria-describedby=\"@(option.SubLabel is not null ? optionId + \"-item-hint\" : null)\"", view);
		Assert.Contains("id=\"@(optionId + \"-item-hint\")\"", view.Replace("@(optionId+\"-item-hint\")", "@(optionId + \"-item-hint\")"));
	}

	[Fact]
	public void RadioGroup_CarriesTheGovUkFrontendModule()
	{
		// _Checkbox carries the equivalent; without it the group is plain markup with none of
		// the component's own behaviour bound.
		var view = ReadView("Views", "Journey", "_Radio.cshtml");
		Assert.Contains("data-module=\"govuk-radios\"", view);
	}

	// ── Close checking exercise: repeated control names ───────────────────────────────

	[Fact]
	public void SummaryPage_CloseButton_NamesItsExerciseInVisibleText()
	{
		// The Close button repeats once per exercise section down the page. Identical accessible
		// names would leave no way to tell one section's button from the next (#378/#385/#379).
		var view = ReadView("Views", "WindowAdmin", "Summary.cshtml");

		Assert.Contains("Close<span class=\"govuk-visually-hidden\"> @exercise.Name</span>", view);
		Assert.Contains("@exercise.CloseLink", view);
	}

	// ── #466 slice 3: the summary lists every exercise, including display-only ────────

	[Fact]
	public void SummaryPage_EditAndValidateLinks_NameTheirExercise()
	{
		// Edit and Validate repeat once per exercise section, same rule as Close above (#378/#385/#379).
		var view = ReadView("Views", "WindowAdmin", "Summary.cshtml");

		Assert.Contains("Edit<span class=\"govuk-visually-hidden\"> @exercise.Name</span>", view);
		Assert.Contains("Validate<span class=\"govuk-visually-hidden\"> @exercise.Name</span>", view);
		Assert.Contains("@exercise.EditLink", view);
		Assert.Contains("@exercise.ValidateLink", view);
	}

	[Fact]
	public void SummaryPage_TagsEachDataFilesPurposeAndStatus_NotItsFiles()
	{
		// The summary is an overview for admins who are not technical. It tags each data file as
		// Journey or Data share and shows if it is supplied; the file names are on the Data tab.
		var view = ReadView("Views", "WindowAdmin", "Summary.cshtml");

		Assert.Contains("govuk-tag--blue\">Journey</strong>", view);
		Assert.Contains("govuk-tag--purple\">Data share</strong>", view);
		Assert.Contains("DatasetStatusTags.Label(dataset.Status)", view);
		Assert.DoesNotContain("dataset.IngressFile", view);
		Assert.DoesNotContain("dataset.SchemaFile", view);
	}

	[Fact]
	public void SummaryPage_SendRequestsButton_NamesItsExercise()
	{
		// AB#301022: like Close, this button repeats once per closed exercise down the page, so
		// it names its exercise in a visually hidden suffix, as Close, Edit and Validate do.
		var view = ReadView("Views", "WindowAdmin", "Summary.cshtml");

		Assert.Contains("Send requests for processing<span class=\"govuk-visually-hidden\"> for @exercise.Name</span>", view);
		Assert.Contains("@exercise.SendRequestsLink", view);
	}

	[Fact]
	public void ClosePage_TitleMatchesItsHeading()
	{
		// Every page sets ViewData/ViewBag Title and it matches the <h1>, same words, sentence case.
		var view = ReadView("Views", "WindowAdmin", "Close.cshtml");

		Assert.Contains("ViewBag.Title = $\"Close {Model.ExerciseLabel} early?\";", view);
		Assert.Contains("<h1 class=\"govuk-heading-l\">Close @Model.ExerciseLabel early?</h1>", view);
	}

	[Fact]
	public void SendRequestsPage_TitleMatchesItsHeading()
	{
		// AB#301022: same rule as the Close page — the title and the <h1> are the same words.
		var view = ReadView("Views", "WindowAdmin", "SendRequests.cshtml");

		Assert.Contains("ViewBag.Title = $\"Send {Model.ExerciseLabel} requests for processing\";", view);
		Assert.Contains("<h1 class=\"govuk-heading-l\">Send @Model.ExerciseLabel requests for processing</h1>", view);
	}

	// ── Create checking exercise (#466 slice 3) ─────────────────────────────────────────

	[Fact]
	public void CreateCheckingExercise_SetsATitleAndOneHeading()
	{
		var view = ReadView("Views", "WindowAdmin", "CreateCheckingExercise.cshtml");

		Assert.Contains("ViewData[\"Title\"]", view);
		Assert.Equal(1, CountOccurrences(view, "<h1"));
		Assert.DoesNotContain("href=\"#\"", view);
	}

	[Fact]
	public void AddExerciseData_SetsATitleAndOneHeading()
	{
		var view = ReadView("Views", "WindowAdmin", "AddExerciseData.cshtml");

		Assert.Contains("ViewBag.Title", view);
		Assert.Equal(1, CountOccurrences(view, "<h1"));
		Assert.DoesNotContain("href=\"#\"", view);
	}

	[Fact]
	public void AddExerciseData_AsksInclusionOnlyUnderTheJourneyAnswer()
	{
		var view = ReadView("Views", "WindowAdmin", "AddExerciseData.cshtml");

		// A data share has no inclusion, so the question is revealed only by "Pupil data for the journeys".
		var journey = view.IndexOf("Pupil data for the journeys", StringComparison.Ordinal);
		var conditional = view.IndexOf("<govuk-radios-item-conditional>", journey, StringComparison.Ordinal);
		var inclusion = view.IndexOf("<govuk-radios for=\"Inclusion\">", StringComparison.Ordinal);
		var conditionalEnd = view.IndexOf("</govuk-radios-item-conditional>", journey, StringComparison.Ordinal);
		var share = view.IndexOf("Data share only", StringComparison.Ordinal);

		Assert.Equal(1, CountOccurrences(view, "<govuk-radios for=\"Inclusion\">"));
		Assert.True(journey < conditional && conditional < inclusion && inclusion < conditionalEnd && conditionalEnd < share);
	}

	// ── #466 Task 23: the exercise tabs on Check Your Pupil Data ──────────────────────

	[Theory]
	[InlineData("_ExerciseTable.cshtml")]
	[InlineData("_VerticalSummary.cshtml")]
	public void ExerciseTabPartials_HaveNoPlaceholderLinks(string partial)
	{
		var view = ReadView("Views", "CheckYourPupilData", partial);

		Assert.DoesNotContain("href=\"#\"", view);
	}

	[Fact]
	public void VerticalSummary_GroupTitlesAreHeadingsBelowTheDatasetHeading()
	{
		// The dataset title is the h2. Each group's title is a real heading one level down, so a
		// screen reader user can move between the groups.
		var view = ReadView("Views", "CheckYourPupilData", "_VerticalSummary.cshtml");

		Assert.Contains("<h2 class=\"govuk-heading-l\">@summary.Label</h2>", view);
		Assert.Contains("<h3 class=\"govuk-heading-m\">@group.Title</h3>", view);
	}

	[Fact]
	public void VerticalSummary_SubGroupTitlesAreHeadingsOneLevelBelowTheirGroup()
	{
		// Each sub-group's title is a real heading one level below its group, so a screen reader
		// user can move between the sub-groups.
		var view = ReadView("Views", "CheckYourPupilData", "_VerticalSummary.cshtml");

		Assert.Contains("<h4 class=\"govuk-heading-s\">@subSection.Title</h4>", view);
	}

	[Theory]
	[InlineData("_ExerciseTable.cshtml")]
	public void ExerciseTabPartials_ScrollRegionCarriesRoleAndLabel(string partial)
	{
		// A wide table otherwise pushes the page off-screen on a small viewport; the region has
		// to be keyboard-scrollable (tabindex) and name what it holds (aria-label), same rule as
		// the existing inclusion tabs' moj-scrollable-pane.
		var view = ReadView("Views", "CheckYourPupilData", partial);

		Assert.Contains("moj-scrollable-pane", view);
		Assert.Contains("role=\"region\"", view);
		Assert.Contains("tabindex=\"0\"", view);
		Assert.Contains("aria-label=", view);
	}

	[Fact]
	public void ExerciseTable_SearchBoxHasARealLabel()
	{
		var view = ReadView("Views", "CheckYourPupilData", "_ExerciseTable.cshtml");

		Assert.Contains("for=\"@searchId\"", view);
		Assert.Contains("id=\"@searchId\"", view);
	}

	[Fact]
	public void ExerciseTable_TakesItsLearnerNounFromTheTab()
	{
		// KS4 exercise tabs use this partial too, and a KS4 school says "pupil", not "student". The
		// label names the selected dataset's searchable columns, so it never promises less (or
		// more) than the search matches.
		var view = ReadView("Views", "CheckYourPupilData", "_ExerciseTable.cshtml");

		Assert.Contains("ExerciseSearchLabel.For(Model.LearnerNoun, table.Selected)", view);
		Assert.DoesNotContain("by first or last name", view);
		Assert.DoesNotContain("No students", view);
	}

	[Fact]
	public void ExerciseTable_ControlIdsCarryTheTabKey()
	{
		// An exercise split by inclusion renders this partial twice on one page. A fixed id would
		// be repeated, and a label's for= would then name the first tab's control.
		var view = ReadView("Views", "CheckYourPupilData", "_ExerciseTable.cshtml");

		Assert.Contains("var searchId = $\"search-{Model.Key}\";", view);
		Assert.Contains("var datasetId = $\"dataset-{Model.Key}\";", view);
	}

	[Fact]
	public void ExerciseTable_DatasetSelectorHasARealLabel()
	{
		var view = ReadView("Views", "CheckYourPupilData", "_ExerciseTable.cshtml");

		Assert.Contains("for=\"@datasetId\"", view);
		Assert.Contains("id=\"@datasetId\"", view);
	}

	[Fact]
	public void ExerciseTable_PaginatesThroughThePaginationWindow_NotOneLinkPerPage()
	{
		// A few hundred students otherwise produce hundreds of tab stops and a screen reader
		// reads every number (see PaginationWindow's own remarks).
		var view = ReadView("Views", "CheckYourPupilData", "_ExerciseTable.cshtml");

		Assert.Contains("PaginationWindow.Build(table.Page, table.TotalPages)", view);
		Assert.DoesNotContain("for (var page = 0; page <", view);
	}

	[Fact]
	public void Index_BranchesOnExerciseTabs_AndKeepsTheInclusionTabsFallback()
	{
		// The single most important rule for #466 Task 23: a window whose exercises draw no
		// tabs — every KS2 and KS4 window today — must still render the inclusion tabs exactly
		// as it always has. The fallback branch must not be commented out.
		var view = ReadView("Views", "CheckYourPupilData", "Index.cshtml");

		Assert.Contains("Model.CheckingExerciseTabs.Count > 0", view);
		Assert.Contains("_PupilSection", view);
		Assert.DoesNotContain("@* <govuk-tabs>", view);
	}

	// ── helpers ──────────────────────────────────────────────────────────────

	private static int CountOccurrences(string text, string value)
	{
		int count = 0, index = 0;
		while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
		{
			count++;
			index += value.Length;
		}
		return count;
	}

	// ── Exercise releases: repeated "Make live" links ──────────────────────────────────

	[Fact]
	public void ExerciseReleases_MakeLiveLink_NamesItsReleaseForScreenReaders()
	{
		// One "Make live" link per earlier release. Identical accessible names leave no way to
		// tell one row's link from the next (the #378 rule).
		var view = ReadView("Views", "WindowAdmin", "CreateCheckingExercise.cshtml");

		Assert.Contains("Make live<span class=\"govuk-visually-hidden\"> release @release.Number</span>", view);
	}

	[Fact]
	public void MakeReleaseLive_TitleMatchesItsHeading()
	{
		var view = ReadView("Views", "WindowAdmin", "MakeReleaseLive.cshtml");

		Assert.Contains("ViewBag.Title = $\"Make release {Model.Release.Number} live\";", view);
		Assert.Contains("<h1 class=\"govuk-heading-l\">Make release @Model.Release.Number live</h1>", view);
	}

	// ── #389 Redundant hidden instructions on Provide Evidence ────────────────────────

	[Fact]
	public void FileUploadPartial_KeepsTheHintVisible_ButDoesNotNameItInTheInputsDescription()
	{
		// #389: in our reading of the audit (JAWS on Chrome, unconfirmed with the auditor),
		// Chrome exposes a native file input as a button, and JAWS, rather than reading its
		// aria-describedby aloud, tells the user to press JAWS key + Alt + R to hear
		// "descriptive text", which would have been the hint already visible under the heading.
		// The hint stays on the page; the input's description names the count line and,
		// when there is one, the error (QuestionPartialModel.DescribedBy, pinned by
		// QuestionPartialModelDescribedByTests). An id of fileUpload-hint anywhere in the
		// partial would be the first step to bringing the detour back.
		var view = ReadView("Views", "Journey", "_FileUpload.cshtml");

		Assert.Contains("@Model.Question.Hint", view);
		Assert.DoesNotContain("fileUpload-hint", view);
		Assert.Contains("aria-describedby=\"@Model.DescribedBy\"", view);
	}

	// ── #380 File upload not operable with Dragon NaturallySpeaking ─────────────────

	[Fact]
	public void FileUploadPartial_UsesTheJavaScriptEnhancedFileUpload()
	{
		// #380: Dragon cannot activate a native <input type="file"> in Chrome (Nuance: "not
		// supported"; alphagov/reported-bugs#35). GOV.UK Frontend's enhanced File upload
		// (5.9.0+, bundled here as 6.5.1) replaces it with a real <button> Dragon can name.
		// Opting in is the wrapper with data-module; initAll() in the layout does the rest.
		// The input keeps its id, name, accept and aria-describedby — the module reads them.
		var view = ReadView("Views", "Journey", "_FileUpload.cshtml");

		Assert.Matches(
			"<div class=\"govuk-file-upload-wrapper\" data-module=\"govuk-file-upload\">\\s*<input class=\"govuk-file-upload",
			view);
		Assert.Contains("<label class=\"govuk-label\" for=\"fileUpload\">", view);
		Assert.Matches("<input[^>]*id=\"fileUpload\"[^>]*name=\"fileUpload\"[^>]*type=\"file\"", view);
	}

	[Theory]
	[InlineData("Views/Admin/Rules/Upload.cshtml", "file")]
	[InlineData("Views/ContentStaging/Index.cshtml", "bundle")]
	public void AdminFileInputs_UseTheJavaScriptEnhancedFileUpload(string relativePath, string id)
	{
		// #380 is "believed to be global": every raw file input gets the same wrapper, and keeps
		// its label (the module throws without label[for=id]) and its hint description.
		var view = ReadView(relativePath.Split('/'));

		Assert.Matches(
			"<div class=\"govuk-file-upload-wrapper\" data-module=\"govuk-file-upload\">\\s*<input class=\"govuk-file-upload\"[^>]*id=\"" + id + "\"",
			view);
		Assert.Contains("for=\"" + id + "\"", view);
	}

	[Fact]
	public void SchemaUpload_TagHelper_TurnsOnTheJavaScriptEnhancements()
	{
		// The tag helper renders the same wrapper when asked; the default is the app-wide
		// GovUkFrontendOptions.DefaultFileUploadJavaScriptEnhancements, which is left false so a
		// future tag-helper upload opts in deliberately and gets its scripts checked (see #380).
		var view = ReadView("Views", "WindowAdmin", "Schema.cshtml");

		Assert.Matches("<govuk-file-upload[^>]*javascript-enhancements=\"true\"", view);
	}

	// ── #388 "Disclosure triangle" announced on expandable sections ───────────────────

	[Theory]
	[InlineData("Views/Journey/_Question.cshtml")]
	[InlineData("Views/ResultIssue/Index.cshtml")]
	public void HelpPanel_IsANativeDetailsElement_WithNoAriaRoleOverride(string relativePath)
	{
		// #388: Android TalkBack announces the help panel's summary as "disclosure triangle".
		// That is TalkBack's name for the native <summary> role (Chromium exposes it as
		// DisclosureTriangle), announced with the expanded or collapsed state and the summary
		// text — name, role and state are all exposed, which is what WCAG 4.1.2 asks for.
		// The panel is the GOV.UK Details component as GOV.UK Frontend 5 ships it, and the
		// decision recorded in docs/technical/frontend/accessibility.md ("Expandable sections") is to keep it:
		// a role="button" on the summary, or a button-with-aria-expanded in its place, changes
		// how the element is exposed on every platform (O'Hara found macOS VoiceOver then drops
		// the state and loses headings nested in the summary) and every screen reader and browser
		// pairing would need re-testing, and it leaves the GOV.UK pattern.
		// This theory goes red if somebody "fixes" the announcement that way. It covers both
		// views that render a help panel: the journey question and the 16-19 results-issue page.
		var view = ReadView(relativePath.Split('/'));

		var detailsStart = view.IndexOf("<details class=\"govuk-details", StringComparison.Ordinal);
		Assert.True(detailsStart >= 0, "the help panel must be a <details class=\"govuk-details…\"> element");
		var detailsEnd = view.IndexOf("</details>", detailsStart, StringComparison.Ordinal);
		Assert.True(detailsEnd > detailsStart, "the help panel's <details> must be closed");
		var panel = view[detailsStart..detailsEnd];

		Assert.Contains("<summary class=\"govuk-details__summary\">", panel);
		Assert.Contains("govuk-details__summary-text", panel);
		Assert.Matches(@"govuk-details__summary-text"">\s*\S", panel);
		Assert.DoesNotContain("role=", panel);
		Assert.DoesNotContain("aria-expanded", panel);
		Assert.DoesNotContain("<button", panel);

		// Contextual help is visible when the page loads. The disclosure stays so a user can
		// collapse it; "open" is the native details attribute, not a scripted expansion.
		var openingTag = panel[..panel.IndexOf('>')];
		Assert.Matches(@"<details[^>]*\sopen(?:\s|$)", openingTag);
	}

	// ── #568 Storage browser upload in parts ───────────────────────────────────────────

	[Fact]
	public void StorageUpload_FileInput_IsDescribedByItsHint()
	{
		var view = ReadView("Views", "StorageAdmin", "Container.cshtml");
		Assert.Contains("id=\"files-hint\"", view);
		Assert.Matches("<input[^>]*id=\"files\"[^>]*aria-describedby=\"files-hint\"", view);
	}

	[Fact]
	public void StorageUpload_FileInput_UsesTheJavaScriptEnhancedFileUpload()
	{
		// #380: Dragon users choose files through GOV.UK's enhanced control here too. The
		// script reaches the native input by name because the module takes id="files" for its
		// button, and places its field error above the wrapper, where the GDS error sits.
		var view = ReadView("Views", "StorageAdmin", "Container.cshtml");
		// ReadView joins its segments under src/DfE.CheckPerformanceData.Web, so it reads
		// scripts as readily as views (one segment per directory — never an embedded
		// backslash, which the Linux runner would treat as part of a file name).
		var script = ReadView("wwwroot", "js", "storage-chunked-upload.js");

		Assert.Matches("<div class=\"govuk-file-upload-wrapper\" data-module=\"govuk-file-upload\">\\s*<input class=\"govuk-file-upload\" id=\"files\"", view);
		Assert.Contains("querySelector('input[name=\"files\"]')", script);
		Assert.DoesNotContain("getElementById('files')", script);
		Assert.Contains("closest('.govuk-file-upload-wrapper')", script);
	}

	// A live region announces reliably only when it is already in the DOM, empty, before the
	// script writes to it (the same finding as evidence-upload-validation.js).
	[Fact]
	public void StorageUpload_StatusRegion_IsPresentAndEmptyAtLoad()
	{
		var view = ReadView("Views", "StorageAdmin", "Container.cshtml");
		Assert.Contains("<div id=\"upload-status\" class=\"govuk-body\" role=\"status\" aria-live=\"polite\"></div>", view);
	}

	// Cancel is a real button and the no-JS reader is told how to get the bigger limit.
	[Fact]
	public void StorageUpload_HasARealCancelButton_AndANoScriptSentence()
	{
		var view = ReadView("Views", "StorageAdmin", "Container.cshtml");
		Assert.Matches("<button type=\"button\" id=\"upload-cancel\"", view);
		Assert.Contains("To upload bigger files, turn on JavaScript in your browser.", view);
	}

	[Fact]
	public void StorageUpload_ProgressElement_HasAnAccessibleName()
	{
		var view = ReadView("Views", "StorageAdmin", "Container.cshtml");
		Assert.Matches("<progress[^>]*id=\"upload-progress\"[^>]*aria-label=\"Upload progress\"", view);
	}

	// The native progress element is announced by the status line at 25% steps, so the visible
	// percentage is hidden from assistive technology to avoid a second, noisy announcement.
	[Fact]
	public void StorageUpload_VisiblePercentage_IsHiddenFromAssistiveTechnology()
	{
		var view = ReadView("Views", "StorageAdmin", "Container.cshtml");
		Assert.Matches("<span id=\"upload-percent\"[^>]*aria-hidden=\"true\"", view);
	}

	// Author display rules beat the browser's [hidden] rule, so idle upload controls need their own.
	[Fact]
	public void StorageUpload_HiddenControls_AreHiddenByAScopedRule()
	{
		var css = ReadCss();
		Assert.Contains("#storage-upload-form [hidden]", css);
	}

	// ── #566 Start-page banners: one region per banner, each with its own accessible name ──

	[Fact]
	public void HomeBanner_IsARegion_LabelledByItsOwnTitleAndHeading()
	{
		var partial = ReadView("Views", "Shared", "Components", "HomeBanners", "_Banner.cshtml");

		Assert.Contains("role=\"region\"", partial);
		Assert.Contains("data-module=\"govuk-notification-banner\"", partial);
		// Both ids carry the banner's own id, so several banners on one page never share a label.
		Assert.Contains("aria-labelledby=\"home-banner-@Model.Id-title home-banner-@Model.Id-heading\"", partial);
		Assert.Contains("<h2 class=\"govuk-notification-banner__title\" id=\"home-banner-@Model.Id-title\">Important</h2>", partial);
		Assert.Contains("id=\"home-banner-@Model.Id-heading\"", partial);
	}

	[Fact]
	public void StartPage_RendersBannersThroughTheComponent()
	{
		var index = ReadView("Views", "Home", "Index.cshtml");

		Assert.Contains("Component.InvokeAsync(\"HomeBanners\")", index);
	}

	// ── #588 Guidance front page also shows the home page banners ─────────────────────

	[Fact]
	public void ContentTemplate_RendersHomeBanners_GuardedOnShowHomeBanners()
	{
		var view = ReadView("Views", "Page", "Content.cshtml");

		Assert.Contains("Component.InvokeAsync(\"HomeBanners\")", view);
		Assert.Contains("Model.ShowHomeBanners", view);
		// The guard sits above the editor preview notice, so banners stay at the top of the page.
		Assert.True(
			view.IndexOf("Model.ShowHomeBanners", StringComparison.Ordinal)
				< view.IndexOf("Model.IsPreview", StringComparison.Ordinal));
	}

	// ── Page followers screens ────────────────────────────────────────────────────────

	[Theory]
	[InlineData("Views/PageFollowerAdmin/Index.cshtml")]
	[InlineData("Views/PageFollowerAdmin/Detail.cshtml")]
	[InlineData("Views/Shared/Notifications/_PageFollowers.cshtml")]
	public void PageFollowerViews_UseNoEmptyLinks_AndPaginateWithTheWindowHelper(string relativePath)
	{
		var view = ReadView(relativePath.Split('/'));

		Assert.DoesNotContain("href=\"#\"", view);
		if (view.Contains("<govuk-pagination>", StringComparison.Ordinal))
		{
			Assert.Contains("PaginationWindow.Build", view);
		}
	}

	[Fact]
	public void PageFollowersPartial_GivesEveryCheckboxARealLabel_AndKeepsTheTwoFormsApart()
	{
		var view = ReadView("Views", "Shared", "Notifications", "_PageFollowers.cshtml");

		Assert.Contains("<label class=\"govuk-label govuk-checkboxes__label\" for=\"follower-@i\"", view);
		Assert.Contains("govuk-visually-hidden\">Select @row.Email", view);
		// The filter form closes before the unsubscribe form opens.
		Assert.True(
			view.IndexOf("</form>", StringComparison.Ordinal) < view.LastIndexOf("<form method=\"post\"", StringComparison.Ordinal));
	}

	// ── Media library index ─────────────────────────────────────────────────────────────

	[Fact]
	public void MediaLibraryIndex_LinksToBothReports()
	{
		var view = ReadView("Views", "MediaLibrary", "Index.cshtml");

		Assert.Contains("href=\"/admin/media/reports/alt-text\"", view);
		Assert.Contains("href=\"/admin/media/reports/size\"", view);
	}

	[Fact]
	public void AltTextReport_TitleMatchesTheH1_TablesHaveCaptionsAndHeaders_AndEachLinkNamesItsRow()
	{
		var view = ReadView("Views", "MediaLibrary", "AltTextReport.cshtml");

		Assert.Contains("ViewData[\"Title\"] = \"Alt text report\"", view);
		Assert.Contains("<h1 class=\"govuk-heading-xl\">Alt text report</h1>", view);
		Assert.Contains("<caption class=\"govuk-table__caption govuk-table__caption--m\">Library images</caption>", view);
		Assert.Contains("<caption class=\"govuk-table__caption govuk-table__caption--m\">Where images are used</caption>", view);
		Assert.Contains("scope=\"col\"", view);
		Assert.Contains("class=\"govuk-summary-card\"", view);
		// Two pagination landmarks on one page need different names.
		Assert.Contains("PaginationWindow.Build", view);
		Assert.Contains("landmark-label=\"Library images\"", view);
		Assert.Contains("landmark-label=\"Where images are used\"", view);
		// Each fix link repeats, so a hidden suffix names its row.
		Assert.Contains("<span class=\"govuk-visually-hidden\">", view);
		Assert.DoesNotContain("href=\"#\"", view);
		Assert.DoesNotContain("Html.Raw", view);
	}

	[Fact]
	public void SizeReport_TitleMatchesTheH1_TheTableHasACaptionAndHeaders_AndTotalsAreSummaryCards()
	{
		var view = ReadView("Views", "MediaLibrary", "SizeReport.cshtml");

		Assert.Contains("ViewData[\"Title\"] = \"Size report\"", view);
		Assert.Contains("<h1 class=\"govuk-heading-xl\">Size report</h1>", view);
		Assert.Contains("<caption class=\"govuk-table__caption govuk-table__caption--m\">Largest images</caption>", view);
		Assert.Contains("scope=\"col\"", view);
		Assert.Contains("class=\"govuk-summary-card\"", view);
		Assert.Contains("class=\"govuk-summary-list\"", view);
		Assert.Contains("<span class=\"govuk-visually-hidden\">", view);
		Assert.DoesNotContain("href=\"#\"", view);
		Assert.DoesNotContain("Html.Raw", view);
	}

	[Fact]
	public void MediaCropsAndSizes_UseSummaryCards_PreviewsHaveAltText_AndRepeatedLinksNameTheirCard()
	{
		var view = ReadView("Views", "MediaLibrary", "_MediaVariants.cshtml");

		Assert.Contains("class=\"govuk-summary-card app-media-variant\"", view);
		Assert.Contains("class=\"govuk-summary-list\"", view);
		Assert.Contains("alt=\"@variant.PreviewAlt\"", view);
		// The same page can show the image in several ways, so each link names its card.
		Assert.Contains("<span class=\"govuk-visually-hidden\"> (@(use.IsBlock ? \"edit content block\" : \"edit page\"), @variant.Title)</span>", view);
		Assert.Contains("aria-labelledby=\"@MediaVariantViewModel.SectionId-heading\"", view);
		Assert.DoesNotContain("href=\"#\"", view);
		Assert.DoesNotContain("Html.Raw", view);
		Assert.Contains("_MediaVariants.cshtml", ReadView("Views", "MediaLibrary", "Detail.cshtml"));
	}

	[Fact]
	public void MediaLibraryIndex_TitleMatchesTheH1_AndEveryControlHasALabel()
	{
		var view = ReadView("Views", "MediaLibrary", "Index.cshtml");

		Assert.Contains("ViewData[\"Title\"] = Model.Heading;", view);
		// In a folder, the h1 is the folder name, the same words as the title.
		Assert.Contains("<h1 class=\"govuk-heading-xl\" data-media-folder-heading>@Model.Folder.Name</h1>", view);
		Assert.Contains("<label class=\"govuk-label govuk-label--s\" for=\"new-folder-name\">", view);
		Assert.Contains("<label class=\"govuk-label\" for=\"move-target\">", view);
		Assert.Contains("for=\"subfolders\"", view);
		Assert.Contains("<h1 class=\"govuk-heading-xl\">Media library</h1>", view);
		Assert.Contains("<label class=\"govuk-label\" for=\"files\">", view);
		Assert.Contains("<label class=\"govuk-label\" for=\"search\">", view);
		Assert.Contains("<label class=\"govuk-label\" for=\"sort\">", view);
		Assert.Contains("for=\"missingAlt\"", view);
		Assert.Contains("for=\"unused\"", view);
		Assert.DoesNotContain("href=\"#\"", view);
		Assert.DoesNotContain("Html.Raw", view);
	}

	[Fact]
	public void MediaLibraryIndex_HasAnErrorSummary_ALiveRegion_AndPaginationWindow()
	{
		var view = ReadView("Views", "MediaLibrary", "Index.cshtml");

		// The error summary links to the file control, and comes before the h1.
		Assert.Contains("class=\"govuk-error-summary\"", view);
		Assert.Contains("<a href=\"#files\">", view);
		Assert.True(view.IndexOf("govuk-error-summary", StringComparison.Ordinal) < view.IndexOf("<h1", StringComparison.Ordinal));
		// Upload progress and outcomes are announced.
		Assert.Contains("role=\"status\" aria-live=\"polite\"", view);
		Assert.Contains("PaginationWindow.Build", view);
		// The file name is the link text, so the thumbnail is decorative.
		Assert.Contains("alt=\"\"", view);
	}

	[Fact]
	public void DeleteUnusedImages_TitleMatchesTheH1_ListsTheImagesInATable_AndPostsWithAToken()
	{
		var view = ReadView("Views", "MediaLibrary", "DeleteUnused.cshtml");

		Assert.Contains("ViewData[\"Title\"] = \"Delete unused images\"", view);
		Assert.Contains("<h1 class=\"govuk-heading-l\">Delete unused images</h1>", view);
		Assert.Contains("<caption class=\"govuk-table__caption govuk-table__caption--m\">Images to delete (@count)</caption>", view);
		Assert.Contains("scope=\"col\"", view);
		Assert.Contains("class=\"govuk-warning-text\"", view);
		Assert.Contains("@Html.AntiForgeryToken()", view);
		Assert.Contains("class=\"govuk-button govuk-button--warning\"", view);
		Assert.DoesNotContain("href=\"#\"", view);
		Assert.DoesNotContain("Html.Raw", view);
	}

	[Fact]
	public void MediaLibraryIndex_UsesTheFullWidthAdminLayout()
	{
		var view = ReadView("Views", "MediaLibrary", "Index.cshtml");

		Assert.Contains("ViewData[\"AdminWide\"] = true;", view);
	}

	// The View control works without JavaScript: a GET form with a labelled select and a button.
	// site.js submits the form when the select changes; the button then sits in a noscript.
	// The form carries the search, filters and sort, so a change of view keeps them.
	[Fact]
	public void MediaLibraryIndex_ViewControl_IsALabelledSelectInAGetForm_ThatKeepsTheFilters()
	{
		var view = ReadView("Views", "MediaLibrary", "Index.cshtml");

		Assert.Contains("<form method=\"get\" action=\"/admin/media\" data-media-library-view-form>", view);
		Assert.Contains("<label class=\"govuk-label\" for=\"view\">View</label>", view);
		Assert.Contains("<select class=\"govuk-select\" id=\"view\" name=\"view\" data-auto-submit=\"true\">", view);
		Assert.Contains("<noscript><button type=\"submit\" class=\"govuk-button govuk-button--secondary\">Show</button></noscript>", view);
		Assert.Contains("<input type=\"hidden\" name=\"search\"", view);
		Assert.Contains("<input type=\"hidden\" name=\"view\" value=\"@Model.View\" />", view);
		// The View control sits just above the images.
		Assert.True(view.IndexOf("data-media-library-view-form", StringComparison.Ordinal)
			< view.IndexOf("data-media-library-region", StringComparison.Ordinal));
		Assert.True(view.IndexOf("data-media-library-filters", StringComparison.Ordinal)
			< view.IndexOf("data-media-library-view-form", StringComparison.Ordinal));
	}

	// Details is a GOV.UK table: a caption, column headers, and a decorative thumbnail because the
	// file name is the link text.
	[Fact]
	public void MediaLibraryIndex_DetailsView_IsATableWithACaptionAndColumnHeaders()
	{
		var view = ReadView("Views", "MediaLibrary", "Index.cshtml");

		Assert.Contains("<table class=\"govuk-table app-media-details\" data-media-library-table>", view);
		Assert.Contains("<caption class=\"govuk-table__caption govuk-table__caption--m\">Images</caption>", view);
		foreach (var header in new[] { "Image", "Name", "Details" })
			Assert.Contains($"<th scope=\"col\" class=\"govuk-table__header\">{header}</th>", view);
		Assert.Contains("<img src=\"@item.ThumbnailUrl\" alt=\"\" loading=\"lazy\" decoding=\"async\" class=\"app-media-details__img\" />", view);
	}

	[Fact]
	public void MediaLibraryIndex_LargeView_ListsOneImagePerRow_WithADecorativeImage()
	{
		var view = ReadView("Views", "MediaLibrary", "Index.cshtml");

		Assert.Contains("<ul class=\"govuk-list app-media-large\" data-media-library-large>", view);
		Assert.Contains("<img src=\"@item.LargeUrl\" alt=\"\" loading=\"lazy\" decoding=\"async\"", view);
	}

	[Fact]
	public void MediaLibraryIndex_DeleteUnusedLink_IsALinkStyledAsAButton()
	{
		var view = ReadView("Views", "MediaLibrary", "Index.cshtml");

		Assert.Matches("<a href=\"@Model.DeleteUnusedUrl\" role=\"button\" draggable=\"false\" class=\"govuk-button govuk-button--warning\"\\s+data-module=\"govuk-button\" data-media-delete-unused-link>Delete unused images</a>", view);
	}

	[Fact]
	public void MediaLibraryDetail_TitleMatchesTheH1()
	{
		var view = ReadView("Views", "MediaLibrary", "Detail.cshtml");

		Assert.Contains("ViewData[\"Title\"] = Model.FileName", view);
		Assert.Contains(">@Model.FileName</h1>", view);
		Assert.DoesNotContain("Html.Raw", view);
	}

	[Fact]
	public void MediaLibraryDetail_FormsHaveLabels_HintsTokens_AndFileErrorsReachTheSummary()
	{
		var view = ReadView("Views", "MediaLibrary", "Detail.cshtml");

		// Alt text guidance is hint text, in the GOV.UK way of describing images.
		Assert.Contains("<govuk-textarea for=\"Metadata.AltText\"", view);
		Assert.Contains("Describe what the image shows and why it is there.", view);
		Assert.Contains("Do not start with “Image of”.", view);
		Assert.Contains("decorative", view);
		Assert.Contains("<govuk-textarea for=\"Metadata.Caption\"", view);
		Assert.Contains("<govuk-input for=\"Metadata.Credit\"", view);
		Assert.Contains("<govuk-input for=\"Metadata.Tags\"", view);
		// The file control is plain markup, so its error is added to the generated summary by hand.
		Assert.Contains("<label class=\"govuk-label govuk-label--s\" for=\"file\">", view);
		Assert.Contains("Context.AddPageError", view);
		Assert.Contains("Every page that uses this image will show the new file. Earlier versions of pages keep the file they were saved with.", view);
		// Both forms post with a token (a literal action gets none from the tag helper).
		Assert.Equal(2, view.Split("@Html.AntiForgeryToken()").Length - 1);
		Assert.DoesNotContain("href=\"#\"", view);
	}

	[Fact]
	public void MediaLibraryDetail_VersionTableHasHeaders_CopyLinkIsAnEnhancement_AndDeleteLinkIsAButton()
	{
		var view = ReadView("Views", "MediaLibrary", "Detail.cshtml");

		Assert.Contains("<caption class=\"govuk-table__caption govuk-table__caption--m\">Version history</caption>", view);
		Assert.Contains("scope=\"col\"", view);
		// The public link is a read-only field that works without JavaScript; the script reveals the button.
		Assert.Contains("<label class=\"govuk-label govuk-label--s\" for=\"public-url\">", view);
		Assert.Contains("readonly", view);
		Assert.Contains("data-media-copy-link hidden", view);
		Assert.Contains("role=\"status\"", view);
		Assert.Contains("media-library-detail.js", view);
		Assert.Contains("role=\"button\" draggable=\"false\" data-module=\"govuk-button\"", view);
	}

	[Fact]
	public void MoveEmbedded_TitleMatchesTheH1_TheTableHasHeaders_AndTheFormHasAToken()
	{
		var view = ReadView("Views", "MediaLibrary", "MoveEmbedded.cshtml");

		Assert.Contains("ViewData[\"Title\"] = \"Move embedded images\"", view);
		Assert.Contains("<h1 class=\"govuk-heading-xl\">Move embedded images</h1>", view);
		Assert.Contains("<caption class=\"govuk-table__caption govuk-table__caption--m\">Pages</caption>", view);
		Assert.Contains("<caption class=\"govuk-table__caption govuk-table__caption--m\">Content blocks</caption>", view);
		Assert.Contains("scope=\"col\"", view);
		Assert.Contains("class=\"govuk-summary-list\"", view);
		// A literal action gets no token from the tag helper.
		Assert.Contains("action=\"/admin/media/move-embedded\"", view);
		Assert.Contains("@Html.AntiForgeryToken()", view);
		Assert.DoesNotContain("href=\"#\"", view);
		Assert.DoesNotContain("Html.Raw", view);
	}

	[Fact]
	public void MoveEmbeddedResult_TitleMatchesTheH1_AndTheFailureTableHasHeaders()
	{
		var view = ReadView("Views", "MediaLibrary", "MoveEmbeddedResult.cshtml");

		Assert.Contains("ViewData[\"Title\"] = \"Embedded images moved\"", view);
		Assert.Contains("<h1 class=\"govuk-heading-xl\">Embedded images moved</h1>", view);
		Assert.Contains("<caption class=\"govuk-table__caption govuk-table__caption--m\">Pages left as they were</caption>", view);
		Assert.Contains("<caption class=\"govuk-table__caption govuk-table__caption--m\">Content blocks left as they were</caption>", view);
		Assert.Contains("scope=\"col\"", view);
		Assert.Contains("<span class=\"govuk-visually-hidden\">Warning</span>", view);
		Assert.DoesNotContain("href=\"#\"", view);
		Assert.DoesNotContain("Html.Raw", view);
	}

	[Fact]
	public void MediaLibraryDelete_TitleMatchesTheH1_WarnsBeforeDeleting_AndListsUsagesInstead()
	{
		var view = ReadView("Views", "MediaLibrary", "Delete.cshtml");

		Assert.Contains("ViewData[\"Title\"] = \"Delete image\"", view);
		Assert.Contains("<h1 class=\"govuk-heading-l\">Delete image</h1>", view);
		Assert.Contains("govuk-warning-text", view);
		Assert.Contains("<span class=\"govuk-visually-hidden\">Warning</span>", view);
		Assert.Contains("@if (Model.CanDelete)", view);
		Assert.Contains("@Html.AntiForgeryToken()", view);
		Assert.Contains("This image is used on @Model.Usage.UsedOn", view);
		Assert.Contains("@MediaUsageSummary.OnlyInOlderVersionsMessage", view);
		Assert.Contains("<partial name=\"~/Views/MediaLibrary/_MediaUsageLists.cshtml\" model=\"Model.Usage\" />", view);
		Assert.DoesNotContain("Html.Raw", view);
		Assert.DoesNotContain("href=\"#\"", view);
	}

	// Both groups have a heading under the page's h2, and each repeated "edit" link names its page.
	[Fact]
	public void MediaUsageLists_GroupPagesUnderHeadings_AndNameEachLink()
	{
		var view = ReadView("Views", "MediaLibrary", "_MediaUsageLists.cshtml");

		Assert.Contains("<h3 class=\"govuk-heading-m\">Used on these pages</h3>", view);
		Assert.Contains("<h3 class=\"govuk-heading-m\">Only in older versions of these pages</h3>", view);
		Assert.Contains("href=\"/admin/pages/@usagePage.PageNodeId\">@usagePage.Title<span class=\"govuk-visually-hidden\"> (edit page)</span>", view);
		Assert.Contains("<h3 class=\"govuk-heading-m\">Used in these content blocks</h3>", view);
		Assert.Contains(">@block.Key<span class=\"govuk-visually-hidden\"> (edit content block)</span>", view);
		Assert.DoesNotContain("Html.Raw", view);
		Assert.DoesNotContain("href=\"#\"", view);

		var detail = ReadView("Views", "MediaLibrary", "Detail.cshtml");
		Assert.Contains("<h2 class=\"govuk-heading-l\">Where the image is used</h2>", detail);
		Assert.Contains("<partial name=\"~/Views/MediaLibrary/_MediaUsageLists.cshtml\" model=\"usage\" />", detail);
	}

	// ── Image widget ────────────────────────────────────────────────────────────────────

	// The Image widget's edit form posts every prop, because the props builder resets any prop it
	// does not see. Each visible control has a label, and a refused save shows the GOV.UK error
	// message beside the field the error summary links to.
	[Fact]
	public void ImageWidgetEditForm_LabelsEveryControl_PostsEveryProp_AndShowsFieldErrors()
	{
		var view = ReadView("Views", "Shared", "ContentPages", "_EditWidget.cshtml");
		var start = view.IndexOf("case \"image\":", StringComparison.Ordinal);
		Assert.True(start > 0, "_EditWidget.cshtml has no image case.");
		var image = view[start..view.IndexOf("break;", start, StringComparison.Ordinal)];

		foreach (var prop in new[] { "mediaId", "alt", "decorative", "caption", "credit", "width", "align", "href", "crop", "aspect", "focal" })
			Assert.Contains($"\"{prop}\"", image);
		foreach (var labelled in new[] { "mediaId", "alt", "caption", "credit", "href", "crop", "aspect", "focal", "decorative" })
			Assert.Contains($"for=\"@FieldId(\"{labelled}\")\"", image);
		// Width and alignment are radios in a fieldset named by its legend. Each radio has its own
		// label, and the first radio has the field id, so the error summary link lands on it.
		Assert.Contains(">Width</legend>", image);
		Assert.Contains(">Alignment</legend>", image);
		Assert.Contains("var id = value == ImageWidgetProps.FullWidth ? FieldId(\"width\")", image);
		Assert.Contains("var id = value == \"\" ? FieldId(\"align\")", image);
		Assert.Contains("<label class=\"govuk-label govuk-radios__label\" for=\"@id\">", image);

		Assert.Contains("id=\"@FieldId(", view);
		Assert.Contains("govuk-form-group--error", view);
		Assert.Contains("<p id=\"@FieldId(field)-error\" class=\"govuk-error-message\">", view);
		Assert.Contains("<span class=\"govuk-visually-hidden\">Error:</span>", view);
		// A refused widget opens its edit form so the editor sees the errors.
		Assert.Contains("open=\"@(rejected is not null ? \"open\" : null)\"", view);
	}

	[Fact]
	public void ContentEditor_ShowsAnErrorSummary_ForARefusedWidget()
	{
		var summary = ReadView("Views", "PageTreeAdmin", "_WidgetEditErrorSummary.cshtml");
		Assert.Contains("class=\"govuk-error-summary\" data-module=\"govuk-error-summary\"", summary);
		Assert.Contains("<h2 class=\"govuk-error-summary__title\">There is a problem</h2>", summary);
		Assert.Contains("href=\"#wf-@error.Field-@rejected.Path\"", summary);
		Assert.DoesNotContain("Html.Raw", summary);

		var edit = ReadView("Views", "ContentPage", "Edit.cshtml");
		Assert.Contains("@await Html.PartialAsync(\"~/Views/PageTreeAdmin/_WidgetEditErrorSummary.cshtml\")", edit);
		// The layout adds "Error: " to the page title.
		Assert.Contains("if (WidgetEditError.Read(TempData) is not null) ViewData[\"HasError\"] = true;", edit);
	}

	[Fact]
	public void ImageWidget_IsAFigureWithAnAltAttribute_AndTheSiteCssSizesIt()
	{
		var view = ReadView("Views", "Shared", "ContentPages", "Widgets", "_Image.cshtml");
		Assert.Contains("<figure class=\"@image.CssClass\">", view);
		Assert.Contains("alt=\"@image.Alt\"", view);
		Assert.Contains("loading=\"lazy\" decoding=\"async\"", view);
		Assert.DoesNotContain("Html.Raw", view);

		var css = ReadCss();
		foreach (var rule in new[] { ".app-image {", ".app-image img {", ".app-image--two-thirds", ".app-image--one-half",
			".app-image--one-third", ".app-image--align-left", ".app-image--align-right", ".app-image--align-centre" })
			Assert.Contains(rule, css);
		// Full width on a phone; the grid widths apply from the GOV.UK tablet break.
		Assert.Contains("@media (min-width: 40.0625em)", css[css.IndexOf(".app-image {", StringComparison.Ordinal)..]);
	}

	// The folder page: its title is its h1, every form control has a label, and a refused change
	// shows an error summary that links to the control.
	[Fact]
	public void MediaFolder_TitleMatchesTheH1_AndEveryControlHasALabel()
	{
		var view = ReadView("Views", "MediaLibrary", "Folder.cshtml");

		Assert.Contains("ViewData[\"Title\"] = $\"Folder: {Model.Folder.Name}\";", view);
		Assert.Contains("<h1 class=\"govuk-heading-l\">Folder: @Model.Folder.Name</h1>", view);
		Assert.Contains("<label class=\"govuk-label\" for=\"folder-name\">", view);
		Assert.Contains("<label class=\"govuk-label\" for=\"folder-parent\">", view);
		Assert.Contains("<a href=\"#folder-name\">", view);
		Assert.Contains("@section Breadcrumbs", view);
		Assert.DoesNotContain("Html.Raw", view);
	}

	// ── #800 Per-window rules page: title, breadcrumb and GOV.UK components ─────────────

	[Fact]
	public void WindowRulesPage_TitleMatchesItsSingleHeading()
	{
		// The layout prefixes the document title with "Error: " when the form fails, so the
		// title must hold the same words as the page's one heading — nothing else.
		var view = ReadView("Views", "WindowAdmin", "Rules.cshtml");

		Assert.Contains("ViewBag.Title = Model.Title;", view);
		Assert.Contains("<h1 class=\"govuk-heading-xl\">@Model.Title</h1>", view);
		Assert.Equal(1, view.Split("<h1", StringSplitOptions.None).Length - 1);
	}

	[Fact]
	public void WindowRulesPage_RendersItsBreadcrumb_InTheLayoutSection_NotInline()
	{
		// Same rule as the content page: the breadcrumb is repeated navigation, so it sits in
		// the layout's Breadcrumbs section, which renders before <main>.
		var view = ReadView("Views", "WindowAdmin", "Rules.cshtml");
		var layout = ReadView("Views", "Shared", "_Layout.cshtml");

		Assert.Contains("@section Breadcrumbs {", view);
		Assert.Contains("RenderSection(\"Breadcrumbs\", required: false)", layout);

		var headerSectionStart = layout.IndexOf("@section Header {", StringComparison.Ordinal);
		var breadcrumbRender = layout.IndexOf("RenderSection(\"Breadcrumbs\"", StringComparison.Ordinal);
		var renderBody = layout.IndexOf("@RenderBody()", StringComparison.Ordinal);
		Assert.InRange(breadcrumbRender, headerSectionStart, renderBody);
	}

	[Fact]
	public void WindowRulesPage_UsesGovUkComponents_AndNoInlineHandlers()
	{
		// The page is built from GOV.UK Frontend components only, and a GET-only read-only page
		// carries no event handlers of its own.
		var view = ReadView("Views", "WindowAdmin", "Rules.cshtml");

		Assert.Contains("govuk-summary-card", view);
		Assert.Contains("govuk-summary-list", view);
		Assert.Contains("govuk-back-link", view);
		Assert.DoesNotContain("onclick", view, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public void NotificationRuleForm_TriggerRadiosAndListSelect_HaveLabelsAndAFieldset()
	{
		var view = ReadView("Views", "NotificationRules", "Edit.cshtml");

		Assert.Contains("<legend", view);
		Assert.Contains("for=\"ScopeListKey\"", view);
		Assert.Contains("id=\"ScopeListKey\"", view);
		Assert.Contains("for=\"Trigger-PagePublished\"", view);
		Assert.Contains("for=\"Trigger-ListJoined\"", view);
		Assert.Contains("id=\"Trigger-PagePublished\"", view);
		Assert.Contains("id=\"Trigger-ListJoined\"", view);
	}

	// ── Notification views: title, button link, link target and time rules ─────────────

	private static IEnumerable<(string Name, string Source)> AllViews()
	{
		var repoRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFilePath())!, "..", "..", ".."));
		var views = Path.Combine(repoRoot, "src", "DfE.CheckPerformanceData.Web", "Views");
		return Directory.EnumerateFiles(views, "*.cshtml", SearchOption.AllDirectories)
			.Select(path => (Path.GetRelativePath(views, path).Replace(Path.DirectorySeparatorChar, '/'), File.ReadAllText(path)));
	}

	[Fact]
	public void EveryLinkStyledAsAButton_HasTheButtonAttributes()
	{
		var anchor = new System.Text.RegularExpressions.Regex(
			"<a\\b[^>]*govuk-button[^>]*>", System.Text.RegularExpressions.RegexOptions.Singleline);
		var offenders = AllViews()
			.Where(view => anchor.Matches(view.Source).Any(m =>
				!m.Value.Contains("role=\"button\"") || !m.Value.Contains("draggable=\"false\"")
				|| !m.Value.Contains("data-module=\"govuk-button\"")))
			.Select(view => view.Name).ToList();

		Assert.True(offenders.Count == 0, "Link buttons without role, draggable and data-module: " + string.Join(", ", offenders));
	}

	private static readonly string[] NotificationAreas =
	[
		"ContentPage/", "DevImpersonationEmail/", "EmailLog/", "EmailTemplateTestSend/", "EmailTemplatesAdmin/", "MailingListAdmin/",
		"NotificationRules/", "NotificationSends/", "NotificationStats/", "NotificationSuppressions/", "Notifications/",
		"NotifySettings/", "NotifyTestEmail/", "PageFollowerAdmin/", "PageTreeAdmin/PublishAndNotify", "SubscriberAdmin/",
	];

	[Fact]
	public void ViewsThatShowAnErrorSummaryFromTheirModel_TellTheLayoutSoTheTitleGetsItsPrefix()
	{
		// An error summary driven by ModelState gets the "Error: " title prefix for free. One driven by a
		// view model property needs ViewData["HasError"]. Partials share the host page's title.
		var offenders = AllViews()
			.Where(view => !Path.GetFileName(view.Name).StartsWith('_')
				&& NotificationAreas.Any(area => view.Name.StartsWith(area, StringComparison.Ordinal))
				&& view.Source.Contains("govuk-error-summary")
				&& !view.Source.Contains("HasError")
				&& !view.Source.Contains("ModelState"))
			.Select(view => view.Name).ToList();

		Assert.True(offenders.Count == 0, "Error summary without HasError: " + string.Join(", ", offenders));
	}

	[Fact]
	public void NoViewHardCodesTheErrorTitlePrefix()
	{
		var offenders = AllViews()
			.Where(view => System.Text.RegularExpressions.Regex.IsMatch(view.Source, """ViewData\["Title"\][^;]*"Error: """))
			.Select(view => view.Name).ToList();

		Assert.True(offenders.Count == 0, "The layout adds the prefix; remove it from: " + string.Join(", ", offenders));
	}

	[Fact]
	public void Unsubscribe_ConfirmationHoldsAPostFormToTheSameUrl()
	{
		var view = ReadView("Views", "Notifications", "Unsubscribe.cshtml");

		Assert.Contains("<form method=\"post\" action=\"/notifications/unsubscribe/@Model.Token\">", view);
	}

	[Fact]
	public void Unsubscribe_TitleMatchesTheH1InEveryState()
	{
		var view = ReadView("Views", "Notifications", "Unsubscribe.cshtml");

		Assert.DoesNotContain("ViewData[\"Title\"] = \"Stop these emails\";", view);
		Assert.Contains("Model.Target is null ? \"This link has already been used or is no longer valid\"", string.Join(" ", view.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
		Assert.DoesNotContain("already unsubscribed", view);
		Assert.Contains("\"Stop these emails\"", view);
	}

	[Fact]
	public void SubscriberPerson_FollowedPageLinkGoesToTheEditPageSubscribersTab()
	{
		var view = ReadView("Views", "SubscriberAdmin", "Person.cshtml");

		Assert.Contains("href=\"/admin/pages/@followedPage.PageId/edit#subscribers\"", view);
		Assert.DoesNotContain("/admin/pages/@followedPage.PageId#subscribers", view);
	}

	[Fact]
	public void Person_EmailsSection_WithTwoEmailsSharingASubject_GivesEachLinkADistinctAccessibleName()
	{
		// Two emails can carry the same subject, so the subject alone makes two links with one name.
		// A visually hidden suffix with the send time tells them apart for a screen reader.
		var view = ReadView("Views", "SubscriberAdmin", "Person.cshtml");
		var link = view.Split('\n').Single(l => l.Contains("/admin/notifications/email-log/@email.Id"));

		Assert.Contains("@email.Subject<span class=\"govuk-visually-hidden\">", link);
		Assert.Contains("@email.CreatedAtUtc", link);
		Assert.Contains("</span></a>", link);
	}

	[Fact]
	public void AdminViewsShowUtc_NotLondonTime()
	{
		// Admin and operations pages show UTC. No view may format an instant as London time, except
		// the views below. The template schedule form takes UK wall-clock input and keeps UK time.
		// The home banner pages and the page version history table are older views that edit and
		// show UK wall-clock publish windows. They are exempt until their owners change them.
		var exempt = new HashSet<string>
		{
			"EmailTemplatesAdmin/Schedule.cshtml",
			"HomeBanners/Edit.cshtml",
			"HomeBanners/Index.cshtml",
			"HomeBanners/Versions.cshtml",
			"PageTreeAdmin/_VersionHistoryList.cshtml"
		};

		var offenders = AllViews()
			.Where(view => !exempt.Contains(view.Name)
				&& (view.Source.Contains("ToLondonString") || view.Source.Contains("(UK time)")))
			.Select(view => view.Name).ToList();

		Assert.True(offenders.Count == 0, "Views using UK time: " + string.Join(", ", offenders));
	}

	[Theory]
	[InlineData("Index.cshtml")]
	[InlineData("TokenPreferences.cshtml")]
	public void PreferencesPages_HowOften_IsAFieldsetWithALegendAndLabelledRadios(string viewName)
	{
		var page = ReadView("Views", "Notifications", viewName);
		var partial = ReadView("Views", "Shared", "_HowOften.cshtml");

		Assert.Contains("<partial name=\"_HowOften\"", page);
		Assert.Contains("<fieldset class=\"govuk-fieldset\"", partial);
		Assert.Contains("How often do you want emails about pages?", partial);
		Assert.Contains("class=\"govuk-label govuk-radios__label\" for=\"@id\"", partial);
		Assert.Contains("aria-describedby=\"@hintId\"", partial);
	}

	[Fact]
	public void FollowPage_RateLimitedEmailField_HasAnInlineMessageAndDescribedBy()
	{
		var view = ReadView("Views", "Notifications", "FollowPage.cshtml");

		Assert.Contains("id=\"email-limit-error\"", view);
		Assert.Contains("aria-describedby=\"@(invalid ? \"email-error\" : limited ? \"email-limit-error\" : null)\"", view);
	}

	[Fact]
	public void AntiforgeryFailurePage_TitleMatchesItsOneH1_AndLinksBackToTheForm()
	{
		var view = ReadView("Views", "Shared", "AntiforgeryFailure.cshtml");

		Assert.Contains("ViewData[\"Title\"] = \"Your session has changed\";", view);
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(view, "<h1[ >]"));
		Assert.Contains(">Your session has changed</h1>", view);
		Assert.Contains("href=\"@Model.ReturnUrl\"", view);
	}

	[Fact]
	public void NotifyFakeTag_IsATextTag_NotColourOnly()
	{
		// The tag says in words that the console fake is in use, so the state does not rely on colour.
		var view = ReadView("Views", "Shared", "_NotifyFakeTag.cshtml");

		Assert.Contains("<strong class=\"govuk-tag", view);
		Assert.Contains("@NotifyFakeLabel.Text", view);
		Assert.DoesNotContain("aria-hidden", view);
	}

	// ── Contact us form honeypot ──────────────────────────────────────────────────────

	[Fact]
	public void ContactForm_HidesTheHoneypot_FromAssistiveTechnologyKeyboardsAndAutofill()
	{
		var view = ReadView("Views", "Contact", "Index.cshtml");

		// The wrapper is hidden by a stylesheet class (no inline style: the CSP blocks it) and
		// from the accessibility tree.
		Assert.Contains("<div class=\"app-contact-website\" aria-hidden=\"true\">", view);
		Assert.Matches(@"\.app-contact-website\s*\{\s*display:\s*none;", ReadCss());

		var input = view[view.IndexOf("name=\"@ContactFormViewModel.HoneypotField\"", StringComparison.Ordinal)..];
		input = input[..input.IndexOf("/>", StringComparison.Ordinal)];
		Assert.Contains("tabindex=\"-1\"", input);
		Assert.Contains("autocomplete=\"off\"", input);
		Assert.Contains("aria-hidden=\"true\"", input);
	}

	[Fact]
	public void ContactForm_TitleMatchesItsHeading()
	{
		var view = ReadView("Views", "Contact", "Index.cshtml");

		Assert.Contains("ViewBag.Title = \"Contact us\";", view);
		Assert.Contains("<h1 class=\"govuk-heading-xl\">Contact us</h1>", view);
	}

	[Fact]
	public void ContactForm_WrapsItsFileInput_InTheEnhancedGovUkFileUpload()
	{
		var view = ReadView("Views", "Contact", "Index.cshtml");

		var wrapper = view.IndexOf("<div class=\"govuk-file-upload-wrapper\" data-module=\"govuk-file-upload\">", StringComparison.Ordinal);
		var input = view.IndexOf("type=\"file\"", StringComparison.Ordinal);
		Assert.True(wrapper >= 0 && wrapper < input);
	}

	// ── Notification admin pages: the title and the h1 hold the same words ─────────────

	[Fact]
	public void NotifySendingPage_BuildsItsTitleAndHeadingFromOneString()
	{
		var view = ReadView("Views", "NotifySettings", "Sending.cshtml");

		Assert.Contains("ViewData[\"Title\"] = heading;", view);
		Assert.Contains("<h1 class=\"govuk-fieldset__heading\">@heading</h1>", view);
	}

	[Fact]
	public void TemplatePreviewPage_BuildsItsTitleAndHeadingFromOneString_DraftMarkerIncluded()
	{
		var view = ReadView("Views", "EmailTemplatesAdmin", "Preview.cshtml");

		Assert.Contains("ViewData[\"Title\"] = heading;", view);
		Assert.Contains("<h1 class=\"govuk-heading-l\">@heading</h1>", view);
		Assert.Contains("(draft)", view);
	}

	[Fact]
	public void NotificationListLinks_CarryAVisuallyHiddenRowSuffix()
	{
		foreach (var (folder, file) in new[]
		{
			("NotificationSends", "Index.cshtml"),
			("PageFollowerAdmin", "Detail.cshtml"),
			("NotificationStats", "Index.cshtml")
		})
		{
			var view = ReadView("Views", folder, file);
			Assert.Contains("<span class=\"govuk-visually-hidden\"> sent @", view);
		}
	}
}
