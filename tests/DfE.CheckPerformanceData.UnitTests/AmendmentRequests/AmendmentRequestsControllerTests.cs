using System.Text;
using System.Text.Json;
using DfE.CheckPerformanceData.Application.AmendmentRequests;
using DfE.CheckPerformanceData.Application.Analytics;
using DfE.CheckPerformanceData.Application.CheckYourPupilData;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Journey;
using DfE.CheckPerformanceData.Application.LandingPage;
using DfE.CheckPerformanceData.Application.RequestSubmission;
using DfE.CheckPerformanceData.Domain.Enums;
using DfE.CheckPerformanceData.Web.Controllers.AmendmentRequests;
using DfE.CheckPerformanceData.Web.Controllers.Journey;
using DfE.CheckPerformanceData.Web.Session;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using NSubstitute;
using DfE.CheckPerformanceData.Application.UnitTests.WindowManagement;
// Alias, not a namespace import: WindowManagement also declares a CheckingWindowDto and this
// file already uses the LandingPage one.
using ICheckingExerciseService = DfE.CheckPerformanceData.Application.WindowManagement.ICheckingExerciseService;
using CheckingExerciseDto = DfE.CheckPerformanceData.Application.WindowManagement.CheckingExerciseDto;
using CheckingExerciseExtensionDto = DfE.CheckPerformanceData.Application.WindowManagement.CheckingExerciseExtensionDto;
using DfE.CheckPerformanceData.Web.Common;
using LearnerNoun = DfE.CheckPerformanceData.Application.WindowManagement.LearnerNoun;

namespace DfE.CheckPerformanceData.Application.UnitTests.AmendmentRequests;

public class AmendmentRequestsControllerTests
{
    private static readonly Guid WindowId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private readonly IAmendmentRequestsService _service = Substitute.For<IAmendmentRequestsService>();
    private readonly IRequestService _requestService = Substitute.For<IRequestService>();
    private readonly IEditAdviceService _adviceService = Substitute.For<IEditAdviceService>();
    private readonly IAnalyticsService _analytics = Substitute.For<IAnalyticsService>();
    private readonly IBulkSubmissionService _bulkService = Substitute.For<IBulkSubmissionService>();
    private readonly ICheckYourPupilDataService _checkYourPupilData = Substitute.For<ICheckYourPupilDataService>();
    private readonly IQuestionFlowService _flowService = Substitute.For<IQuestionFlowService>();
    private readonly IJourneyViewModelBuilder _viewModelBuilder = Substitute.For<IJourneyViewModelBuilder>();
    private readonly FakeSession _session = new();
    private readonly ICheckingExerciseService _checkingExercises = OpenCheckingExercises.AlwaysOpen();
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();
    private readonly AmendmentRequestsController _sut;

    public AmendmentRequestsControllerTests()
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Features.Set<ISessionFeature>(new TestSessionFeature(_session));

        _sut = new AmendmentRequestsController(_service, _requestService, _adviceService, _analytics, _bulkService, _checkYourPupilData, _flowService, _checkingExercises, _currentUser, _viewModelBuilder)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
        _sut.TempData = new TempDataDictionary(httpContext, Substitute.For<ITempDataProvider>());
    }

    // ── Index ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Index_ReturnsViewResult()
    {
        _service.GetAmendmentRequestsAsync(WindowId).Returns(EmptyResult());

        var result = await _sut.Index(WindowId);

        var vm = Assert.IsType<AmendmentRequestsViewModel>(((ViewResult)result).Model);
        Assert.Empty(vm.Rows);
    }

    [Fact]
    public async Task Index_CallsServiceWithWindowId()
    {
        _service.GetAmendmentRequestsAsync(WindowId).Returns(EmptyResult());

        await _sut.Index(WindowId);

        await _service.Received(1).GetAmendmentRequestsAsync(WindowId);
    }

    [Fact]
    public async Task Index_MarksRowsSelectedFromStoredBulkSelection()
    {
        _service.GetAmendmentRequestsAsync(WindowId).Returns(new AmendmentRequestsResult
        { LearnerNoun = LearnerNoun.Pupil,
            Deadlines = [Deadline(new DateTime(2026, 6, 26, 17, 0, 0))],
            WindowTitle = "Key stage 4",
            Rows =
            [
                new AmendmentRequestDto { PupilName = "Ann Alpha", RequestType = RequestType.Amendment, RequestTypeDescription = "Remove pupil", Status = RequestStatus.ReadyToSubmit, ReferenceNumber = "R1" },
                new AmendmentRequestDto { PupilName = "Bob Beta", RequestType = RequestType.Amendment, RequestTypeDescription = "Remove pupil", Status = RequestStatus.ReadyToSubmit, ReferenceNumber = "R2" }
            ],
            SubmittedRows = [],
            IssueRows = [],
            HasResultsEnquiry = true
        });
        _session.SetBulkSelection(WindowId, new[] { "R1" });

        var result = await _sut.Index(WindowId);

        var vm = Assert.IsType<AmendmentRequestsViewModel>(((ViewResult)result).Model);
        Assert.True(vm.Rows.Single(r => r.ReferenceNumber == "R1").IsSelected);
        Assert.False(vm.Rows.Single(r => r.ReferenceNumber == "R2").IsSelected);
    }

    [Fact]
    public async Task Index_FormatsDeadlineText()
    {
        var endDate = new DateTime(2026, 6, 26, 17, 0, 0);
        _service.GetAmendmentRequestsAsync(WindowId).Returns(new AmendmentRequestsResult
        { LearnerNoun = LearnerNoun.Pupil,
            Deadlines = [Deadline(endDate)],
            WindowTitle = "Key stage 4",
            Rows = [],
            SubmittedRows = [],
            IssueRows = [],
            HasResultsEnquiry = true
        });

        var result = await _sut.Index(WindowId);

        var vm = Assert.IsType<AmendmentRequestsViewModel>(((ViewResult)result).Model);
        Assert.Equal("5pm on Friday 26 June 2026", Assert.Single(vm.Deadlines).DeadlineText);
    }

    [Fact]
    public async Task Index_AnExerciseClosedEarly_SaysWhenToTheMinute()
    {
        // AB#301022: an early close stores an end date that is not on the hour. The sentence used
        // to print the hour only, so a 12:35 close read "passed at 12pm".
        _service.GetAmendmentRequestsAsync(WindowId).Returns(new AmendmentRequestsResult
        { LearnerNoun = LearnerNoun.Pupil,
            Deadlines = [Deadline(new DateTime(2026, 10, 1, 12, 34, 59), isOpen: false)],
            WindowTitle = "Key stage 4",
            Rows = [],
            SubmittedRows = [],
            IssueRows = [],
            HasResultsEnquiry = true
        });

        var result = await _sut.Index(WindowId);

        var vm = Assert.IsType<AmendmentRequestsViewModel>(((ViewResult)result).Model);
        Assert.Equal(
            "The deadline for pupil amendment requests passed at 12:34pm on Thursday 1 October 2026",
            Assert.Single(vm.Deadlines).Sentence);
    }

    // #320: one deadline line per checking exercise, each on its own dates. Before this the page
    // printed the outer window's end once, which on a 16-19 window is the results-enquiry close —
    // months after pupil data shuts, so it told a school it still had time it did not have.
    [Fact]
    public async Task Index_GivesEachCheckingExercise_ItsOwnDeadlineLine()
    {
        _service.GetAmendmentRequestsAsync(WindowId).Returns(new AmendmentRequestsResult
        { LearnerNoun = LearnerNoun.Pupil,
            Deadlines =
            [
                Deadline(new DateTime(2026, 10, 18, 17, 0, 0)),
                Deadline(new DateTime(2027, 3, 31, 17, 0, 0),
                    CheckingExerciseType.ResultsEnquiry, isOpen: false)
            ],
            WindowTitle = "16 to 19",
            Rows = [],
            SubmittedRows = [],
            IssueRows = [],
            HasResultsEnquiry = true
        });

        var result = await _sut.Index(WindowId);

        var vm = Assert.IsType<AmendmentRequestsViewModel>(((ViewResult)result).Model);
        Assert.Equal(
            [CheckingExerciseType.PupilData, CheckingExerciseType.ResultsEnquiry],
            vm.Deadlines.Select(d => d.Exercise));
        Assert.Equal("5pm on Sunday 18 October 2026", vm.Deadlines[0].DeadlineText);
        Assert.Equal("5pm on Wednesday 31 March 2027", vm.Deadlines[1].DeadlineText);
    }

    [Fact]
    public async Task Index_AnOpenExercise_SaysSubmitBy_AndAClosedOne_SaysThePassed()
    {
        _service.GetAmendmentRequestsAsync(WindowId).Returns(new AmendmentRequestsResult
        { LearnerNoun = LearnerNoun.Pupil,
            Deadlines =
            [
                Deadline(new DateTime(2026, 10, 18, 17, 0, 0)),
                Deadline(new DateTime(2026, 6, 26, 17, 0, 0),
                    CheckingExerciseType.ResultsEnquiry, isOpen: false)
            ],
            WindowTitle = "16 to 19",
            Rows = [],
            SubmittedRows = [],
            IssueRows = [],
            HasResultsEnquiry = true
        });

        var result = await _sut.Index(WindowId);

        var vm = Assert.IsType<AmendmentRequestsViewModel>(((ViewResult)result).Model);
        Assert.StartsWith("Submit your", vm.Deadlines[0].Sentence);
        Assert.StartsWith("The deadline for", vm.Deadlines[1].Sentence);
    }

    [Fact]
    public async Task Index_MapsRowsToViewModel()
    {
        _service.GetAmendmentRequestsAsync(WindowId).Returns(new AmendmentRequestsResult
        { LearnerNoun = LearnerNoun.Pupil,
            Deadlines = [Deadline(DateTime.UtcNow)],
            WindowTitle = "Key stage 4",
            Rows =
            [
                new AmendmentRequestDto
                {
                    PupilName = "Jane Smith",
                    RequestType = RequestType.Amendment,
                    RequestTypeDescription = "Remove - Permanently left England",
                    Status = RequestStatus.ReadyToSubmit,
                    ReferenceNumber = "REF001"
                }
            ],
            SubmittedRows = [],
            IssueRows = [],
            HasResultsEnquiry = true
        });

        var result = await _sut.Index(WindowId);

        var vm = Assert.IsType<AmendmentRequestsViewModel>(((ViewResult)result).Model);
        Assert.Single(vm.Rows);
        Assert.Equal("Jane Smith", vm.Rows[0].PupilName);
        Assert.Equal(RequestType.Amendment, vm.Rows[0].RequestType);
        Assert.Equal("Remove - Permanently left England", vm.Rows[0].RequestTypeDescription);
        Assert.Equal(RequestStatus.ReadyToSubmit, vm.Rows[0].Status);
        Assert.Equal("REF001", vm.Rows[0].ReferenceNumber);
    }

    [Fact]
    public async Task Index_MapsSubmittedRowsToViewModel()
    {
        var submitted = new DateTime(2026, 6, 16, 9, 30, 0);
        _service.GetAmendmentRequestsAsync(WindowId).Returns(new AmendmentRequestsResult
        { LearnerNoun = LearnerNoun.Pupil,
            Deadlines = [Deadline(DateTime.UtcNow)],
            WindowTitle = "Key stage 4",
            Rows = [],
            SubmittedRows =
            [
                new SubmittedRequestDto
                {
                    PupilName = "John Doe",
                    RequestType = RequestType.Amendment,
                    RequestTypeDescription = "Remove - Permanently left England",
                    ReferenceNumber = "REF010",
                    Status = RequestStatus.Submitted,
                    Submitted = submitted
                }
            ],
            IssueRows = [],
            HasResultsEnquiry = true
        });

        var result = await _sut.Index(WindowId);

        var vm = Assert.IsType<AmendmentRequestsViewModel>(((ViewResult)result).Model);
        Assert.Single(vm.SubmittedRows);
        Assert.Equal("John Doe", vm.SubmittedRows[0].PupilName);
        Assert.Equal("REF010", vm.SubmittedRows[0].ReferenceNumber);
        Assert.Equal(submitted, vm.SubmittedRows[0].Submitted);
        Assert.Equal("govuk-tag--green", vm.SubmittedRows[0].TagClass);
        Assert.Equal("Submitted", vm.SubmittedRows[0].TagLabel);
        Assert.Equal("16 June 2026", vm.SubmittedRows[0].SubmittedDateText);
    }

    [Fact]
    public async Task Index_WhenSubmittedRowWithdrawn_UsesGreyWithdrawnTag()
    {
        _service.GetAmendmentRequestsAsync(WindowId).Returns(new AmendmentRequestsResult
        { LearnerNoun = LearnerNoun.Pupil,
            Deadlines = [Deadline(DateTime.UtcNow)],
            WindowTitle = "Key stage 4",
            Rows = [],
            SubmittedRows =
            [
                new SubmittedRequestDto
                {
                    PupilName = "John Doe",
                    RequestType = RequestType.Amendment,
                    RequestTypeDescription = "Remove - Permanently left England",
                    ReferenceNumber = "REF011",
                    Status = RequestStatus.Withdrawn,
                    Submitted = DateTime.UtcNow
                }
            ],
            IssueRows = [],
            HasResultsEnquiry = true
        });

        var result = await _sut.Index(WindowId);

        var vm = Assert.IsType<AmendmentRequestsViewModel>(((ViewResult)result).Model);
        Assert.Equal("govuk-tag--grey", vm.SubmittedRows[0].TagClass);
        Assert.Equal("Withdrawn", vm.SubmittedRows[0].TagLabel);
    }

    [Fact]
    public async Task Index_SetsWindowId()
    {
        _service.GetAmendmentRequestsAsync(WindowId).Returns(EmptyResult());

        var result = await _sut.Index(WindowId);

        var vm = Assert.IsType<AmendmentRequestsViewModel>(((ViewResult)result).Model);
        Assert.Equal(WindowId, vm.WindowId);
    }

    // The Results Enquiries tab is hidden on a window that runs no results-enquiry exercise, so the
    // service's answer must reach the view unchanged in both directions.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Index_PassesTheResultsEnquiryExerciseFlagToTheView(bool hasResultsEnquiry)
    {
        _service.GetAmendmentRequestsAsync(WindowId).Returns(EmptyResultWith(hasResultsEnquiry));

        var view = Assert.IsType<ViewResult>(await _sut.Index(WindowId));
        var model = Assert.IsType<AmendmentRequestsViewModel>(view.Model);

        Assert.Equal(hasResultsEnquiry, model.ShowResultsEnquiries);
    }

    [Fact]
    public async Task Index_MapsIssueRowsOntoTheViewModel()
    {
        _service.GetAmendmentRequestsAsync(WindowId).Returns(new AmendmentRequestsResult
        {
            LearnerNoun = LearnerNoun.Pupil,
            Deadlines = [Deadline(DateTime.UtcNow)],
            WindowTitle = "Key stage 4",
            Rows = [],
            SubmittedRows = [],
            IssueRows =
            [
                new ResultsEnquiryIssueDto
                {
                    PupilName = "Alice Smith",
                    Submitted = new DateTime(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc),
                    CypmdId = "500001",
                    TypeLabel = "Missing qualification",
                    QualificationText = "ABRSM level 3",
                    GradeText = "A*",
                    ReferenceNumber = "REF-1"
                }
            ],
            HasResultsEnquiry = true
        });

        var view = Assert.IsType<ViewResult>(await _sut.Index(WindowId));
        var model = Assert.IsType<AmendmentRequestsViewModel>(view.Model);

        var row = Assert.Single(model.IssueRows);
        Assert.Equal("Alice Smith", row.PupilName);
        Assert.Equal("500001", row.CypmdId);
        Assert.Equal("Missing qualification", row.TypeLabel);
        Assert.Equal("ABRSM level 3", row.QualificationText);
        Assert.Equal("A*", row.GradeText);
    }

    // GDS style writes dates out; 01/10/2026 would also collide with the US reading. Matches the
    // Requests tab's existing SubmittedDateText format.
    [Fact]
    public void IssueRowViewModel_FormatsTheDateGdsStyle()
    {
        var row = new IssueRowViewModel
        {
            PupilName = "A", Submitted = new DateTime(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc),
            CypmdId = "", TypeLabel = "", QualificationText = "", GradeText = ""
        };
        Assert.Equal("1 October 2026", row.DateText);
    }

    // ── Edit (advice screen) ───────────────────────────────────────────────────

    [Fact]
    public async Task Edit_WhenDraftNotFound_RedirectsToIndex()
    {
        _requestService.ResumeDraftAsync(WindowId, "REF001").Returns((RequestState?)null);

        var result = await _sut.Edit(WindowId, "REF001");

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("Index", redirect.ActionName);
        Assert.Equal("AmendmentRequests", redirect.ControllerName);
    }

    [Fact]
    public async Task Edit_WhenAdviceNull_RedirectsToIndex()
    {
        _requestService.ResumeDraftAsync(WindowId, "REF001").Returns(SampleJourney());
        _adviceService.BuildAsync(WindowId, "REF001", Arg.Any<RequestState>()).Returns((AmendmentAdvice?)null);

        var result = await _sut.Edit(WindowId, "REF001");

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("Index", redirect.ActionName);
    }

    [Fact]
    public async Task Edit_WhenDraftFound_WritesJourneyToSession()
    {
        _requestService.ResumeDraftAsync(WindowId, "REF001").Returns(SampleJourney());
        _adviceService.BuildAsync(WindowId, "REF001", Arg.Any<RequestState>()).Returns(SampleAdvice());

        await _sut.Edit(WindowId, "REF001");

        var restored = _session.GetRequestState(WindowId);
        Assert.Equal("REF001", restored.ReferenceNumber);
        Assert.Equal(WhatToChange.Remove, restored.SelectedWhatToChange);
    }

    [Fact]
    public async Task Edit_WhenAdviceBuilt_ReturnsAdviceView()
    {
        _requestService.ResumeDraftAsync(WindowId, "REF001").Returns(SampleJourney());
        _adviceService.BuildAsync(WindowId, "REF001", Arg.Any<RequestState>()).Returns(SampleAdvice());

        var result = await _sut.Edit(WindowId, "REF001");

        var view = Assert.IsType<ViewResult>(result);
        Assert.Equal("EditAdvice", view.ViewName);
        var vm = Assert.IsType<EditAdviceViewModel>(view.Model);
        Assert.Equal("REF001", vm.ReferenceNumber);
        Assert.Equal("This request is to remove a pupil. If this is not correct, go back and delete the request.", vm.AdviceText);
    }

    [Fact]
    public async Task Edit_Default_SetsBackUrlToIndex()
    {
        _requestService.ResumeDraftAsync(WindowId, "REF001").Returns(SampleJourney());
        _adviceService.BuildAsync(WindowId, "REF001", Arg.Any<RequestState>()).Returns(SampleAdvice());

        var result = await _sut.Edit(WindowId, "REF001");

        var view = Assert.IsType<ViewResult>(result);
        var vm = Assert.IsType<EditAdviceViewModel>(view.Model);
        Assert.Equal($"/{WindowId}/AmendmentRequests", vm.BackUrl);
    }

    [Fact]
    public async Task Edit_FromBulk_RedirectsToJourneySummaryBypassingAdvice()
    {
        _requestService.ResumeDraftAsync(WindowId, "REF001").Returns(SampleJourney());

        var result = await _sut.Edit(WindowId, "REF001", fromBulk: true);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("Summary", redirect.ActionName);
        Assert.Equal("Journey", redirect.ControllerName);
        Assert.Equal(WindowId, redirect.RouteValues!["windowId"]);
        // The edit-advice interstitial is skipped entirely on the bulk path.
        await _adviceService.DidNotReceive().BuildAsync(WindowId, "REF001", Arg.Any<RequestState>());
        // The summary uses this flag to link back to the batch and hide its submit/save actions.
        Assert.True(_session.IsBulkEditMode(WindowId));
    }

    [Fact]
    public async Task Edit_NotFromBulk_ClearsBulkEditMode()
    {
        _session.SetBulkEditMode(WindowId);
        _requestService.ResumeDraftAsync(WindowId, "REF001").Returns(SampleJourney());
        _adviceService.BuildAsync(WindowId, "REF001", Arg.Any<RequestState>()).Returns(SampleAdvice());

        await _sut.Edit(WindowId, "REF001");

        Assert.False(_session.IsBulkEditMode(WindowId));
    }

    [Fact]
    public async Task Edit_NotFromBulk_SetsSingleEditMode()
    {
        _requestService.ResumeDraftAsync(WindowId, "REF001").Returns(SampleJourney());
        _adviceService.BuildAsync(WindowId, "REF001", Arg.Any<RequestState>()).Returns(SampleAdvice());

        await _sut.Edit(WindowId, "REF001");

        // The summary uses this flag to link back to the Amendment Requests page.
        Assert.True(_session.IsSingleEditMode(WindowId));
    }

    [Fact]
    public async Task Edit_FromBulk_ClearsSingleEditMode()
    {
        _session.SetSingleEditMode(WindowId);
        _requestService.ResumeDraftAsync(WindowId, "REF001").Returns(SampleJourney());

        await _sut.Edit(WindowId, "REF001", fromBulk: true);

        Assert.False(_session.IsSingleEditMode(WindowId));
    }

    [Fact]
    public async Task Edit_FromBulk_PrimesSessionForSummary()
    {
        _requestService.ResumeDraftAsync(WindowId, "REF001").Returns(SampleJourney());

        await _sut.Edit(WindowId, "REF001", fromBulk: true);

        var restored = _session.GetRequestState(WindowId);
        Assert.Equal("REF001", restored.ReferenceNumber);
    }

    // ── Continue ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Continue_WhenTargetIsPage_RedirectsToJourneyPage()
    {
        _session.SetRequestState(WindowId, SampleJourney());
        _adviceService.BuildAsync(WindowId, "REF001", Arg.Any<RequestState>())
            .Returns(SampleAdvice(new ContinueToPage("reason")));

        var result = await _sut.Continue(WindowId, "REF001");

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("Page", redirect.ActionName);
        Assert.Equal("Journey", redirect.ControllerName);
        Assert.Equal("reason", redirect.RouteValues!["pageId"]);
    }

    [Fact]
    public async Task Continue_WhenTargetIsSummary_RedirectsToJourneySummary()
    {
        _session.SetRequestState(WindowId, SampleJourney());
        _adviceService.BuildAsync(WindowId, "REF001", Arg.Any<RequestState>())
            .Returns(SampleAdvice(new ContinueToSummary()));

        var result = await _sut.Continue(WindowId, "REF001");

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("Summary", redirect.ActionName);
        Assert.Equal("Journey", redirect.ControllerName);
    }

    [Fact]
    public async Task Continue_WhenSessionNotReady_RedirectsToIndex()
    {
        var result = await _sut.Continue(WindowId, "REF001");

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("Index", redirect.ActionName);
    }

    [Fact]
    public async Task Edit_WhenDraftFound_EmitsDraftResumedEvent()
    {
        _requestService.ResumeDraftAsync(WindowId, "REF001").Returns(SampleJourney());

        await _sut.Edit(WindowId, "REF001");

        await _analytics.Received(1).TrackAsync(
            Arg.Is<DraftResumedEvent>(e =>
                e.ReferenceNumber == "REF001" &&
                e.WhatToChange == "Remove" &&
                e.CheckingWindowType == "KS4June"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Edit_WhenDraftNotFound_DoesNotEmit()
    {
        _requestService.ResumeDraftAsync(WindowId, "REF001").Returns((RequestState?)null);

        await _sut.Edit(WindowId, "REF001");

        await _analytics.DidNotReceive().TrackAsync(Arg.Any<AnalyticsEvent>(), Arg.Any<CancellationToken>());
    }

    // ── Bulk submission ────────────────────────────────────────────────────────

    // ── BulkReviewDetailed ────────────────────────────────────────────────────

    [Fact]
    public async Task BulkReviewDetailed_NoSelection_ReturnsIndexWithError()
    {
        _service.GetAmendmentRequestsAsync(WindowId).Returns(EmptyResult());

        var result = await _sut.BulkReviewDetailed(WindowId, Array.Empty<string>());

        Assert.IsType<ViewResult>(result);
        Assert.False(_sut.ModelState.IsValid);
    }

    [Fact]
    public async Task BulkReviewDetailed_WithSelection_StoresSelectionAndRedirectsToDetailedPage()
    {
        var result = await _sut.BulkReviewDetailed(WindowId, new[] { "R1", "R2" });

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(AmendmentRequestsController.BulkReviewDetailedPage), redirect.ActionName);
        Assert.Equal(new[] { "R1", "R2" }, _session.GetBulkSelection(WindowId));
    }

    [Fact]
    public async Task BulkReviewDetailedPage_NoStoredSelection_RedirectsToIndex()
    {
        var result = await _sut.BulkReviewDetailedPage(WindowId);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(AmendmentRequestsController.Index), redirect.ActionName);
    }

    [Fact]
    public async Task BulkReviewDetailedPage_BuildsSummaryPerSubmittableAndKeepsDuplicates()
    {
        _session.SetBulkSelection(WindowId, new[] { "R1", "DUP1" });
        _bulkService.BuildReviewAsync(WindowId, Arg.Any<IReadOnlyList<string>>()).Returns(new BulkReviewResult
        {
            Submittable = new[] { new BulkReviewItem { ReferenceNumber = "R1", PupilName = "Ann Alpha", RequestTypeDescription = "Remove pupil" } },
            Duplicates = new[] { new BulkReviewItem { ReferenceNumber = "DUP1", PupilName = "Bob Beta", RequestTypeDescription = "Remove pupil", DuplicateReason = "Already submitted" } }
        });
        _checkYourPupilData.GetCheckingWindowAsync(WindowId).Returns(SampleWindow());

        var journey = SampleJourney();
        journey.QuestionHistory.Add("reason");
        _requestService.ResumeDraftAsync(WindowId, "R1").Returns(journey);
        var config = new QuestionFlowConfig { FirstPageId = "reason", Pages = [] };
        _flowService.GetConfigAsync(WhatToChange.Remove, CheckingWindowType.KS4June).Returns(config);
        _viewModelBuilder.BuildSummaryVm(WindowId, journey, config).Returns(SampleSummaryVm());

        var result = await _sut.BulkReviewDetailedPage(WindowId);

        var view = Assert.IsType<ViewResult>(result);
        var vm = Assert.IsType<BulkReviewDetailedViewModel>(view.Model);
        var item = Assert.Single(vm.Submittable);
        Assert.Equal("R1", item.ReferenceNumber);
        Assert.Single(vm.Duplicates);
    }

    [Fact]
    public async Task BulkReviewDetailedPage_SkipsSubmittableWhoseDraftCannotBeResumed()
    {
        _session.SetBulkSelection(WindowId, new[] { "R1" });
        _bulkService.BuildReviewAsync(WindowId, Arg.Any<IReadOnlyList<string>>()).Returns(new BulkReviewResult
        {
            Submittable = new[] { new BulkReviewItem { ReferenceNumber = "R1", PupilName = "Ann Alpha", RequestTypeDescription = "Remove pupil" } },
            Duplicates = Array.Empty<BulkReviewItem>()
        });
        _checkYourPupilData.GetCheckingWindowAsync(WindowId).Returns(SampleWindow());
        _requestService.ResumeDraftAsync(WindowId, "R1").Returns((RequestState?)null);

        var result = await _sut.BulkReviewDetailedPage(WindowId);

        var view = Assert.IsType<ViewResult>(result);
        var vm = Assert.IsType<BulkReviewDetailedViewModel>(view.Model);
        Assert.Empty(vm.Submittable);
    }

    [Fact]
    public async Task BulkSubmit_SubmitsAndRedirectsToConfirmation()
    {
        _bulkService.SubmitAsync(WindowId, Arg.Any<IReadOnlyList<string>>()).Returns(new BulkSubmissionResult
        {
            Submitted = new[] { "R1", "R2" },
            Skipped = Array.Empty<string>()
        });

        var result = await _sut.BulkSubmit(WindowId, new[] { "R1", "R2" });

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(AmendmentRequestsController.BulkConfirmation), redirect.ActionName);
        Assert.Equal(WindowId, redirect.RouteValues!["windowId"]);
        Assert.Equal("R1,R2", _sut.TempData["BulkSubmittedRefs"]);
    }

    [Fact]
    public async Task BulkSubmit_ClearsStoredBulkSelection()
    {
        _session.SetBulkSelection(WindowId, new[] { "R1", "R2" });
        _bulkService.SubmitAsync(WindowId, Arg.Any<IReadOnlyList<string>>()).Returns(new BulkSubmissionResult
        {
            Submitted = new[] { "R1", "R2" },
            Skipped = Array.Empty<string>()
        });

        await _sut.BulkSubmit(WindowId, new[] { "R1", "R2" });

        Assert.Empty(_session.GetBulkSelection(WindowId));
    }

    // ── AB#301022: bulk submit after the exercise has closed ─────────────────

    [Fact]
    public async Task BulkSubmit_WhenNothingWentBecauseTheExerciseHasClosed_RedirectsWithTheClosedMessage()
    {
        // The review page can be left open across a close. The service refuses each draft whose
        // exercise has shut; the school is told why rather than landing on an empty confirmation.
        _bulkService.SubmitAsync(WindowId, Arg.Any<IReadOnlyList<string>>()).Returns(new BulkSubmissionResult
        {
            Submitted = Array.Empty<string>(),
            Skipped = new[] { "R1", "R2" },
            ClosedExercise = CheckingExerciseType.PupilData
        });
        _checkYourPupilData.GetCheckingWindowAsync(WindowId).Returns(SampleWindow());

        var result = await _sut.BulkSubmit(WindowId, new[] { "R1", "R2" });

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("Index", redirect.ActionName);
        Assert.Equal("CheckYourPupilData", redirect.ControllerName);
        Assert.Equal(
            ClosedExerciseGuard.MessageFor(CheckingExerciseType.PupilData, LearnerNoun.Pupil),
            _sut.TempData[ClosedExerciseGuard.TempDataKey]);
        Assert.Null(_sut.TempData["BulkSubmittedRefs"]);
    }

    [Fact]
    public async Task BulkSubmit_WhenSomeWentAndOthersWereClosed_StillConfirmsTheOnesThatWent()
    {
        _bulkService.SubmitAsync(WindowId, Arg.Any<IReadOnlyList<string>>()).Returns(new BulkSubmissionResult
        {
            Submitted = new[] { "R1" },
            Skipped = new[] { "R2" },
            ClosedExercise = CheckingExerciseType.ResultsEnquiry
        });

        var result = await _sut.BulkSubmit(WindowId, new[] { "R1", "R2" });

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(AmendmentRequestsController.BulkConfirmation), redirect.ActionName);
        Assert.Equal("R1", _sut.TempData["BulkSubmittedRefs"]);
    }

    [Fact]
    public async Task BulkConfirmation_NoTempDataRefs_RedirectsToIndex()
    {
        var result = await _sut.BulkConfirmation(WindowId);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(AmendmentRequestsController.Index), redirect.ActionName);
    }

    [Fact]
    public async Task BulkConfirmation_WithRefs_RendersConfirmationWithLowercaseDeadline()
    {
        _sut.TempData["BulkSubmittedRefs"] = "R1,R2";
        _checkYourPupilData.GetCheckingWindowAsync(WindowId).Returns(SampleWindow());

        var result = await _sut.BulkConfirmation(WindowId);

        var view = Assert.IsType<ViewResult>(result);
        var vm = Assert.IsType<BulkConfirmationViewModel>(view.Model);
        Assert.Equal(new[] { "R1", "R2" }, vm.ReferenceNumbers);
        Assert.Contains("5pm", vm.WindowCloseLabel); // lowercase am/pm
    }

    // #320: the banner offers another amendment, so it must quote the pupil-data close. A window
    // that runs no pupil data checking has no such date, and the banner is dropped rather than
    // falling back to the outer window's end — which on a 16-19 window is months later.
    [Fact]
    public async Task BulkConfirmation_WhenTheWindowHasNoPupilDataExercise_HasNoDeadlineLabel()
    {
        _sut.TempData["BulkSubmittedRefs"] = "R1";
        _checkYourPupilData.GetCheckingWindowAsync(WindowId).Returns(SampleWindow(withExercises: false));

        var result = await _sut.BulkConfirmation(WindowId);

        var vm = Assert.IsType<BulkConfirmationViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Null(vm.WindowCloseLabel);
    }

    // AB#307773: the pupil-data exercise ended on 26 June; an extension gives 933/4290 until
    // 3 July. The banner invites another amendment, so it quotes the date this school has.
    [Theory]
    [InlineData("933/4290", "5pm on Friday 3 July 2026")]
    [InlineData("860/4070", "5pm on Friday 26 June 2026")]
    public async Task BulkConfirmation_QuotesTheSignedInSchoolsOwnDeadline(string laestab, string label)
    {
        _currentUser.OrganisationLaestab.Returns(laestab);
        _sut.TempData["BulkSubmittedRefs"] = "R1";
        var window = SampleWindow();
        window.Exercises.Single().Extensions.Add(new CheckingExerciseExtensionDto
        {
            EndDate = new DateTime(2026, 7, 3, 17, 0, 0),
            Laestabs = ["9334290"]
        });
        _checkYourPupilData.GetCheckingWindowAsync(WindowId).Returns(window);

        var result = await _sut.BulkConfirmation(WindowId);

        var vm = Assert.IsType<BulkConfirmationViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(label, vm.WindowCloseLabel);
    }

    // ── #975: a bulk submission that only partly went through ────────────────

    [Fact]
    public async Task BulkSubmit_StoresTheFailedReferencesAlongsideTheSubmitted()
    {
        _bulkService.SubmitAsync(WindowId, Arg.Any<IReadOnlyList<string>>()).Returns(new BulkSubmissionResult
        {
            Submitted = new[] { "R1" },
            Skipped = new[] { "R2" }
        });

        await _sut.BulkSubmit(WindowId, new[] { "R1", "R2" });

        Assert.Equal("R1", _sut.TempData["BulkSubmittedRefs"]);
        Assert.Equal("R2", _sut.TempData["BulkFailedRefs"]);
    }

    [Fact]
    public async Task BulkConfirmation_WhenSomeRequestsFailed_ListsOnlyTheSubmittedOnes()
    {
        _sut.TempData["BulkSubmittedRefs"] = "R1";
        _sut.TempData["BulkFailedRefs"] = "R2";
        _checkYourPupilData.GetCheckingWindowAsync(WindowId).Returns(SampleWindow());

        var result = await _sut.BulkConfirmation(WindowId);

        var vm = Assert.IsType<BulkConfirmationViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Equal(new[] { "R1" }, vm.ReferenceNumbers);
        Assert.Equal(new[] { "R2" }, vm.FailedReferences);
    }

    [Fact]
    public async Task BulkConfirmation_WhenNothingSubmittedButSomethingFailed_KeepsThePage()
    {
        // BulkSubmit writes the empty join, so an all-failed submission arrives as an empty
        // submitted list with failures. The page keeps its place instead of redirecting away.
        _sut.TempData["BulkSubmittedRefs"] = "";
        _sut.TempData["BulkFailedRefs"] = "R1,R2";
        _checkYourPupilData.GetCheckingWindowAsync(WindowId).Returns(SampleWindow());

        var result = await _sut.BulkConfirmation(WindowId);

        var vm = Assert.IsType<BulkConfirmationViewModel>(Assert.IsType<ViewResult>(result).Model);
        Assert.Empty(vm.ReferenceNumbers);
        Assert.Equal(new[] { "R1", "R2" }, vm.FailedReferences);
    }

    [Fact]
    public async Task BulkSubmit_WithAnEmptySelection_StillEndsAtTheIndexRedirect()
    {
        // Nothing submitted and nothing failed: the confirmation page keeps its old redirect
        // to Index rather than showing an empty list.
        _bulkService.SubmitAsync(WindowId, Arg.Any<IReadOnlyList<string>>()).Returns(new BulkSubmissionResult
        {
            Submitted = Array.Empty<string>(),
            Skipped = Array.Empty<string>()
        });

        await _sut.BulkSubmit(WindowId, Array.Empty<string>());

        var result = await _sut.BulkConfirmation(WindowId);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(AmendmentRequestsController.Index), redirect.ActionName);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static ExerciseDeadlineDto Deadline(
        DateTime endDate,
        CheckingExerciseType exercise = CheckingExerciseType.PupilData,
        bool isOpen = true) =>
        new() { Exercise = exercise, EndDate = endDate, IsOpen = isOpen };

    private static AmendmentRequestsResult EmptyResult() => EmptyResultWith(hasResultsEnquiry: true);

    private static AmendmentRequestsResult EmptyResultWith(bool hasResultsEnquiry) => new()
    {
        LearnerNoun = LearnerNoun.Pupil,
        Deadlines = [Deadline(new DateTime(2026, 6, 26, 17, 0, 0))],
        WindowTitle = "Key stage 4",
        Rows = [],
        SubmittedRows = [],
        IssueRows = [],
        HasResultsEnquiry = hasResultsEnquiry
    };

    private static CheckingWindowDto SampleWindow(bool withExercises = true)
    {
        var endDate = new DateTime(2026, 6, 26, 17, 0, 0);
        return new CheckingWindowDto
        {
            Id = WindowId,
            Title = "KS4 2026",
            EndDate = endDate,
            StartDate = endDate.AddMonths(-3),
            KeyStage = KeyStages.KS4,
            CheckingWindowType = CheckingWindowType.KS4June,
            // The bulk confirmation banner reads the pupil-data exercise's end, not the window's.
            Exercises = withExercises
                ?
                [
                    new CheckingExerciseDto
                    {
                        ExerciseType = CheckingExerciseType.PupilData,
                        StartDate = endDate.AddMonths(-3),
                        EndDate = endDate,
                        TabOrder = 0
                    }
                ]
                : []
        };
    }

    private static SummaryViewModel SampleSummaryVm() => new()
    {
        LearnerNoun = LearnerNoun.Pupil,
        WindowId = WindowId,
        WhatToChange = WhatToChange.Remove,
        PupilName = "Ann Alpha",
        Rows = [],
        FileRows = [],
        BackPageId = "reason",
        MaxEvidencePages = 6
    };

    private static RequestState SampleJourney() => new()
    {
        ReferenceNumber = "REF001",
        SelectedWhatToChange = WhatToChange.Remove,
        CheckingWindow = new CheckingWindowDto
        {
            Id = Guid.NewGuid(),
            Title = "Test Window",
            KeyStage = KeyStages.KS4,
            CheckingWindowType = CheckingWindowType.KS4June,
            StartDate = DateTime.UtcNow.AddDays(-10),
            EndDate = DateTime.UtcNow.AddDays(10)
        }
    };

    private static AmendmentAdvice SampleAdvice(AmendmentContinueTarget? target = null) => new()
    {
        RequestType = WhatToChange.Remove,
        PupilName = "Jane Smith",
        AdviceText = "This request is to remove a pupil. If this is not correct, go back and delete the request.",
        EvidenceMessages = [],
        ContinueTarget = target ?? new ContinueToSummary()
    };

    private sealed class FakeSession : ISession
    {
        private readonly Dictionary<string, byte[]> _store = new();

        public bool TryGetValue(string key, out byte[] value) =>
            _store.TryGetValue(key, out value!);

        public void Set(string key, byte[] value) => _store[key] = value;
        public void Remove(string key) => _store.Remove(key);
        public void Clear() => _store.Clear();
        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool IsAvailable => true;
        public string Id => "test-session";
        public IEnumerable<string> Keys => _store.Keys;
    }

    private sealed class TestSessionFeature(ISession session) : ISessionFeature
    {
        public ISession Session { get; set; } = session;
    }

    // ── #318: a draft whose checking exercise has closed ─────────────────────

    [Fact]
    public async Task Edit_WhenTheDraftsExerciseHasClosed_RedirectsToCheckYourPupilDataWithAMessage()
    {
        // Product decision 2026-08-20: block the resume rather than the submit, so a user never
        // edits a request that could not be sent.
        _requestService.ResumeDraftAsync(WindowId, "REF001").Returns(SampleJourney());
        _adviceService.BuildAsync(WindowId, "REF001", Arg.Any<RequestState>()).Returns(SampleAdvice());
        _checkingExercises.Close();

        var result = await _sut.Edit(WindowId, "REF001");

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("Index", redirect.ActionName);
        Assert.Equal("CheckYourPupilData", redirect.ControllerName);
        Assert.Equal(
            ClosedExerciseGuard.MessageFor(CheckingExerciseType.PupilData, LearnerNoun.Pupil),
            _sut.TempData[ClosedExerciseGuard.TempDataKey]);
    }

    [Fact]
    public async Task Edit_WhenTheDraftsExerciseHasClosed_DoesNotPrimeTheJourneySession()
    {
        _requestService.ResumeDraftAsync(WindowId, "REF001").Returns(SampleJourney());
        _checkingExercises.Close();

        await _sut.Edit(WindowId, "REF001");

        Assert.Null(_session.GetRequestState(WindowId).SelectedWhatToChange);
    }

    // AB#307773: the exercise has ended, but an open extension names one school. The gate is asked
    // about the signed-in school, so only that school may reopen its draft.
    [Theory]
    [InlineData("933/4290", true)]
    [InlineData("860/4070", false)]
    public async Task Edit_WhenOnlyTheSchoolsExtensionIsOpen_ResumesForTheSchoolItNamesOnly(string laestab, bool resumes)
    {
        _currentUser.OrganisationLaestab.Returns(laestab);
        _requestService.ResumeDraftAsync(WindowId, "REF001").Returns(SampleJourney());
        _adviceService.BuildAsync(WindowId, "REF001", Arg.Any<RequestState>()).Returns(SampleAdvice());
        _checkingExercises.OpenOnlyFor("933/4290");

        var result = await _sut.Edit(WindowId, "REF001");

        if (resumes)
            Assert.Equal("EditAdvice", Assert.IsType<ViewResult>(result).ViewName);
        else
            Assert.Equal("CheckYourPupilData", Assert.IsType<RedirectToActionResult>(result).ControllerName);
    }
}
