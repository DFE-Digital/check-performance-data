using DfE.CheckPerformanceData.Application.AmendmentRequests;
using DfE.CheckPerformanceData.Application.Analytics;
using DfE.CheckPerformanceData.Application.CheckYourPupilData;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Journey;
using DfE.CheckPerformanceData.Application.LandingPage;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.RequestSubmission;
using DfE.CheckPerformanceData.Domain.Enums;
using NSubstitute;
using DfE.CheckPerformanceData.Application.UnitTests.WindowManagement;
// Aliases, not a namespace import: WindowManagement also declares a CheckingWindowDto and this
// file uses the LandingPage one, as BulkSubmissionServiceTests does.
using ICheckingExerciseService = DfE.CheckPerformanceData.Application.WindowManagement.ICheckingExerciseService;
using CheckingExerciseDto = DfE.CheckPerformanceData.Application.WindowManagement.CheckingExerciseDto;

namespace DfE.CheckPerformanceData.Application.UnitTests.AmendmentRequests;

// Issue 975, US2: FR-004 / SC-003 — a merge request's email record shows both pupil record
// names joined " and "; the row name stands alone when the draft's MatchedPupil is null or
// the request is not a merge. The assembly is private to BulkSubmissionService, so the pins
// go through the public SubmitAsync and its captured notify call, as every other bulk-submit
// test does.
public sealed class BulkSubmissionMergeTests
{
    private static readonly Guid WindowId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
    private const long Urn = 100000L;
    private static readonly Guid PupilA = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private readonly IRequestRepository _repo = Substitute.For<IRequestRepository>();
    private readonly IRequestService _requestService = Substitute.For<IRequestService>();
    private readonly IRequestNotificationService _notify = Substitute.For<IRequestNotificationService>();
    private readonly ICheckYourPupilDataService _pupilData = Substitute.For<ICheckYourPupilDataService>();
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();
    private readonly IAnalyticsService _analytics = Substitute.For<IAnalyticsService>();
    private readonly ICheckingExerciseService _checkingExercises = OpenCheckingExercises.AlwaysOpen();
    private readonly BulkSubmissionService _sut;

    public BulkSubmissionMergeTests()
    {
        _currentUser.OrganisationUrn.Returns(Urn.ToString());
        _sut = new BulkSubmissionService(_repo, _requestService, _notify, _pupilData, _currentUser, _analytics, _checkingExercises);
    }

    private static AmendmentRequestData Row(string reference, string first, string surname,
        string description = "Merge pupil records") => new()
    {
        ReferenceNumber = reference,
        PupilId = PupilA,
        PupilFirstname = first,
        PupilSurname = surname,
        RequestType = RequestType.Amendment,
        RequestTypeDescription = description,
        Status = RequestStatus.ReadyToSubmit
    };

    // The second pupil record of a merge. Identifiers are synthetic; only the names reach the
    // email record.
    private static PupilDto Matched(string first, string surname) => new()
    {
        Firstname = first,
        Surname = surname,
        Id = Guid.Parse("22222222-2222-2222-2222-222222222222"),
        Sex = "C",
        DateOfBirth = "10/09/2013",
        Age = 12,
        Cypmd_Id = "1000000001",
        Identifier = "1000000001"
    };

    private void SetupWindowDeadline()
    {
        var endDate = new DateTime(2026, 6, 26, 17, 0, 0);
        _pupilData.GetCheckingWindowAsync(WindowId).Returns(new CheckingWindowDto
        {
            Id = WindowId,
            Title = "KS4 2026",
            EndDate = endDate,
            StartDate = endDate.AddMonths(-3),
            KeyStage = KeyStages.KS4,
            CheckingWindowType = CheckingWindowType.KS4June
        });
    }

    private void SetupDraft(string reference, PupilDto? matchedPupil,
        WhatToChange whatToChange = WhatToChange.Merge)
    {
        var state = new RequestState
        {
            ReferenceNumber = reference,
            SelectedWhatToChange = whatToChange,
            MatchedPupil = matchedPupil
        };
        _requestService.ResumeDraftAsync(WindowId, reference).Returns(state);
    }

    [Fact]
    public async Task Submit_MergeRequest_RecordShowsBothNamesJoinedWithAnd()
    {
        _repo.GetAmendmentRequestsAsync(WindowId, Urn).Returns(new[] { Row("R1", "Ann", "Alpha") });
        _repo.GetSubmittedPupilIdsAsync(WindowId, Urn).Returns(Array.Empty<Guid>());
        SetupWindowDeadline();
        SetupDraft("R1", Matched("Cara", "Gamma"));

        var result = await _sut.SubmitAsync(WindowId, new[] { "R1" });

        Assert.Equal(new[] { "R1" }, result.Submitted);
        await _notify.Received(1).NotifyBulkSubmissionConfirmedAsync(
            WindowId, Arg.Any<DateTime>(), Arg.Is<IReadOnlyList<BulkSubmissionReference>>(l =>
                l.Count == 1 &&
                l[0].ReferenceNumber == "R1" &&
                l[0].PupilName == "Ann Alpha and Cara Gamma" &&
                l[0].RequestType == "Merge pupil records"),
            Arg.Any<EmailSubstitutions>());
    }

    [Fact]
    public async Task Submit_MergeRequestWithNoMatchedPupil_RecordShowsTheRowNameAlone()
    {
        _repo.GetAmendmentRequestsAsync(WindowId, Urn).Returns(new[] { Row("R1", "Ann", "Alpha") });
        _repo.GetSubmittedPupilIdsAsync(WindowId, Urn).Returns(Array.Empty<Guid>());
        SetupWindowDeadline();
        SetupDraft("R1", matchedPupil: null);

        var result = await _sut.SubmitAsync(WindowId, new[] { "R1" });

        Assert.Equal(new[] { "R1" }, result.Submitted);
        await _notify.Received(1).NotifyBulkSubmissionConfirmedAsync(
            WindowId, Arg.Any<DateTime>(), Arg.Is<IReadOnlyList<BulkSubmissionReference>>(l =>
                l.Count == 1 &&
                l[0].ReferenceNumber == "R1" &&
                l[0].PupilName == "Ann Alpha"),
            Arg.Any<EmailSubstitutions>());
    }

    [Fact]
    public async Task Submit_NonMergeRequestWithAMatchedPupil_RecordShowsTheRowNameAlone()
    {
        // The " and " join belongs to merges only: a Remove draft that happens to hold a
        // MatchedPupil still shows one name.
        _repo.GetAmendmentRequestsAsync(WindowId, Urn).Returns(new[] { Row("R1", "Ann", "Alpha", "Remove pupil") });
        _repo.GetSubmittedPupilIdsAsync(WindowId, Urn).Returns(Array.Empty<Guid>());
        SetupWindowDeadline();
        SetupDraft("R1", Matched("Cara", "Gamma"), WhatToChange.Remove);

        var result = await _sut.SubmitAsync(WindowId, new[] { "R1" });

        Assert.Equal(new[] { "R1" }, result.Submitted);
        await _notify.Received(1).NotifyBulkSubmissionConfirmedAsync(
            WindowId, Arg.Any<DateTime>(), Arg.Is<IReadOnlyList<BulkSubmissionReference>>(l =>
                l.Count == 1 &&
                l[0].ReferenceNumber == "R1" &&
                l[0].PupilName == "Ann Alpha"),
            Arg.Any<EmailSubstitutions>());
    }
}