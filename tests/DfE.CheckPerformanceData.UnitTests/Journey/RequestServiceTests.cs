using DfE.CheckPerformanceData.Application.AmendmentRequests;
using DfE.CheckPerformanceData.Application.CheckYourPupilData;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Journey;
using DfE.CheckPerformanceData.Application.Journey.Validators;
using DfE.CheckPerformanceData.Application.LandingPage;
using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.RequestSubmission;
using DfE.CheckPerformanceData.Domain.Enums;
using Microsoft.Extensions.Logging;
using NSubstitute;
using CheckingExerciseService = DfE.CheckPerformanceData.Application.WindowManagement.CheckingExerciseService;

namespace DfE.CheckPerformanceData.Application.UnitTests.Journey;

public class RequestServiceTests
{
    private static readonly Guid WindowId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly EmailSubstitutions Substitutions = new("KS4 June", "Pupil", "");

    private readonly IQuestionFlowService _flowService = Substitute.For<IQuestionFlowService>();
    private readonly IRequestStateBlobClient _requestStateBlobClient = Substitute.For<IRequestStateBlobClient>();
    private readonly IRequestRepository _requestRepository = Substitute.For<IRequestRepository>();
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();
    private readonly IRequestBlobClient _requestBlobClient = Substitute.For<IRequestBlobClient>();
    private readonly ILogger<RequestService> _logger = Substitute.For<ILogger<RequestService>>();
    private readonly IQueueService _queueService = Substitute.For<IQueueService>();
    private readonly IRequestNotificationService _requestNotificationService = Substitute.For<IRequestNotificationService>();
    private readonly ICheckYourPupilDataService _checkYourPupilDataService = Substitute.For<ICheckYourPupilDataService>();
    private readonly RequestService _sut;

    public RequestServiceTests()
    {
        _currentUser.UserId.Returns("11111111-1111-1111-1111-111111111111");
        _currentUser.DisplayName.Returns("Test User");
        _currentUser.Email.Returns("test.user@education.gov.uk");
        _currentUser.OrganisationId.Returns("00000000-0000-0000-0000-000000000001");
        _currentUser.OrganisationUrn.Returns("100000");
        _currentUser.Ukprn.Returns("10000000");
        _currentUser.OrganisationName.Returns("Test School");
        // ConfirmDataCorrectAsync reads the window to resolve the pupil-data exercise it stamps on
        // the row; every other path takes the window off the journey.
        _checkYourPupilDataService.GetCheckingWindowAsync(WindowId).Returns(new CheckingWindowDto
        {
            Id = WindowId,
            Title = "KS4 June",
            KeyStage = KeyStages.KS4,
            CheckingWindowType = CheckingWindowType.KS4June,
            StartDate = DateTime.UtcNow.AddDays(-10),
            EndDate = DateTime.UtcNow.AddDays(20)
        });

        _sut = new RequestService(_flowService, _requestStateBlobClient, Substitute.For<IRequestBlobClient>(), _requestRepository, _currentUser, _logger, _queueService, _requestNotificationService, _checkYourPupilDataService,
            new CheckingExerciseService(TimeProvider.System),
            formatValidators: [new DfeNumberFormatValidator(), new PermanentExclusionDfeNumberFormatValidator(), new NcnValidator()]);
    }

    // ── ConfirmRequestAsync — guard checks ──────────────────────────────────

    [Fact]
    public async Task ConfirmRequestAsync_WhenSessionIncomplete_Throws()
    {
        var journey = new RequestState(); // no WhatToChange, CheckingWindow, SelectedPupil

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _sut.ConfirmRequestAsync(WindowId, journey));
    }

    [Fact]
    public async Task ConfirmRequestAsync_WhenConfigNotFound_Throws()
    {
        _flowService.GetConfigAsync(Arg.Any<WhatToChange>(), Arg.Any<CheckingWindowType>())
            .Returns((QuestionFlowConfig?)null);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _sut.ConfirmRequestAsync(WindowId, ValidJourney()));
    }

    [Fact]
    public async Task ConfirmRequestAsync_WhenSelfSubmittedConflict_ThrowsDuplicateRequestException()
    {
        var journey = ValidJourney();
        var userId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        _requestRepository
            .CheckForConflictAsync(
                WindowId,
                journey.SelectedPupil!.Id,
                100000L,
                journey.ReferenceNumber!,
                userId)
            .Returns(new DuplicateCheckResult.SelfSubmitted("REF-CONFLICT", "", "", ""));

        await Assert.ThrowsAsync<DuplicateRequestException>(() =>
            _sut.ConfirmRequestAsync(WindowId, journey));

        await _queueService.DidNotReceive().EnqueueAsync(Arg.Any<string>(), Arg.Any<RequestDocument>());
        await _requestRepository.DidNotReceive().UpsertAsync(Arg.Any<ChangeRequestData>());
    }

    [Fact]
    public async Task ConfirmRequestAsync_WhenNoConflictingRequest_DoesNotThrow()
    {
        _requestRepository
            .CheckForConflictAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<long>(),
                Arg.Any<string>(), Arg.Any<Guid>())
            .Returns(new DuplicateCheckResult.NoConflict());
        var (journey, config) = MakeSubmission();
        SetupConfig(config);

        // Should complete without throwing
        await _sut.ConfirmRequestAsync(WindowId, journey);
    }

    // ── Document building ───────────────────────────────────────────────────

    [Fact]
    public async Task ConfirmRequestAsync_SendsNoEnquiryPart_ForAPupilAmendment()
    {
        // #861: only a results enquiry carries the structured qualification and result.
        var (journey, config) = MakeSubmission();

        var doc = await CaptureDocument(journey, config);

        Assert.Null(doc.Enquiry);
    }

    [Fact]
    public async Task ConfirmRequestAsync_MapsUserAndSchoolDetails()
    {
        var (journey, config) = MakeSubmission();

        var doc = await CaptureDocument(journey, config);

        Assert.Equal("11111111-1111-1111-1111-111111111111", doc.SubmittedBy.UserId);
        Assert.Equal("Test User", doc.SubmittedBy.DisplayName);
        Assert.Equal("100000", doc.School.Urn);
        Assert.Equal("Test School", doc.School.Name);
    }

    [Fact]
    public async Task ConfirmRequestAsync_MapsPupilDetails()
    {
        var (journey, config) = MakeSubmission();

        var doc = await CaptureDocument(journey, config);

        Assert.Equal("Jane", doc.Pupil.Firstname);
        Assert.Equal("Smith", doc.Pupil.Surname);
        Assert.Equal("F", doc.Pupil.Sex);
    }

    [Fact]
    public async Task ConfirmRequestAsync_MapsPupilPincl()
    {
        // The rules engine derives inclusionFlag from the pupil record's Pincl —
        // it is never asked as a journey question.
        var (journey, config) = MakeSubmission();
        journey.SelectedPupil!.Pincl = 402;

        var doc = await CaptureDocument(journey, config);

        Assert.Equal(402, doc.Pupil.Pincl);
    }

    [Fact]
    public async Task ConfirmRequestAsync_MapsPupilMatchRefAsAString()
    {
        // MATCHREF is an opaque identifier: keep leading zeros and all digits.
        var (journey, config) = MakeSubmission();
        journey.SelectedPupil!.MatchRef = "012345678";

        var doc = await CaptureDocument(journey, config);

        Assert.Equal("012345678", doc.Pupil.MatchRef);
    }

    [Fact]
    public async Task ConfirmRequestAsync_SavesChangeRequestToRepository()
    {
        var (journey, config) = MakeSubmission();
        SetupConfig(config);

        await _sut.ConfirmRequestAsync(WindowId, journey);

        await _requestRepository.Received(1).UpsertAsync(Arg.Any<ChangeRequestData>());
    }

    [Fact]
    public async Task ConfirmRequestAsync_UpsertsChangeRequestBeforeEnqueue()
    {
        // The document must carry the ChangeRequest row's Id, so the row has to
        // exist before the document is enqueued.
        var (journey, config) = MakeSubmission();
        SetupConfig(config);
        var callOrder = new List<string>();
        _queueService.EnqueueAsync(Arg.Any<string>(), Arg.Any<RequestDocument>())
            .Returns(_ => { callOrder.Add("enqueue"); return Guid.NewGuid(); });
        _requestRepository.UpsertAsync(Arg.Any<ChangeRequestData>())
            .Returns(_ => { callOrder.Add("db"); return Guid.NewGuid(); });

        await _sut.ConfirmRequestAsync(WindowId, journey);

        Assert.Equal(["db", "enqueue"], callOrder);
    }

    [Fact]
    public async Task ConfirmRequestAsync_DocumentCarriesChangeRequestIdReturnedByUpsert()
    {
        var changeRequestId = Guid.Parse("99999999-8888-7777-6666-555555555555");
        _requestRepository.UpsertAsync(Arg.Any<ChangeRequestData>()).Returns(changeRequestId);
        var (journey, config) = MakeSubmission();

        var doc = await CaptureDocument(journey, config);

        Assert.Equal(changeRequestId, doc.ChangeRequestId);
    }

    [Fact]
    public async Task ConfirmRequestAsync_IncludesAnswersForQuestionPages()
    {
        var config = MakeConfig([
            new JourneyPage { Id = "reason", Questions = [MakeQuestion(QuestionType.Radio, id: "reason")] }
        ]);
        var journey = ValidJourney(
            history: ["reason"],
            answers: new() { ["reason"] = new QuestionAnswer { TextValue = "opted-out" } });

        var doc = await CaptureDocument(journey, config);

        Assert.Single(doc.Answers);
        Assert.Equal("reason", doc.Answers[0].QuestionId);
    }

    [Fact]
    public async Task ConfirmRequestAsync_ExcludesContentPages()
    {
        var config = MakeConfig([
            new JourneyPage { Id = "info", Type = PageType.Content },
            new JourneyPage { Id = "reason", Questions = [MakeQuestion(QuestionType.Radio)] }
        ]);
        var journey = ValidJourney(history: ["info", "reason"]);

        var doc = await CaptureDocument(journey, config);

        Assert.All(doc.Answers, a => Assert.NotEqual("info", a.QuestionId));
    }

    [Fact]
    public async Task ConfirmRequestAsync_ExcludesPupilSearchPages()
    {
        var config = MakeConfig([
            new JourneyPage { Id = "select-pupil", Type = PageType.PupilSearch, PupilKey = JourneyPage.PrimaryKey },
            new JourneyPage { Id = "reason", Questions = [MakeQuestion(QuestionType.Radio, id: "reason")] }
        ]);
        var journey = ValidJourney(history: ["select-pupil", "reason"]);

        var doc = await CaptureDocument(journey, config);

        Assert.All(doc.Answers, a => Assert.NotEqual("select-pupil", a.QuestionId));
        Assert.Single(doc.Answers);
    }

    [Fact]
    public async Task ConfirmRequestAsync_WhenMatchedPupilSet_PopulatesMatchedPupilInDocument()
    {
        var (journey, config) = MakeSubmission();
        journey.MatchedPupil = new PupilDto
        {
            Id = Guid.NewGuid(),
            Firstname = "John",
            Surname = "Doe",
            Sex = "M",
            DateOfBirth = "02/02/2010",
            Age = 16,
            Cypmd_Id = "CYPMD456",
            Identifier = "456456",
            Pincl = 402
        };
        journey.MatchedPupilId = journey.MatchedPupil.Id.ToString();

        var doc = await CaptureDocument(journey, config);

        Assert.NotNull(doc.MatchedPupil);
        Assert.Equal("John", doc.MatchedPupil.Firstname);
        Assert.Equal("Doe", doc.MatchedPupil.Surname);
        Assert.Equal("456456", doc.MatchedPupil.Upn);
        // The rules engine needs Pincl on the matched pupil too, not just the selected pupil.
        Assert.Equal(402, doc.MatchedPupil.Pincl);
    }

    [Fact]
    public async Task ConfirmRequestAsync_WhenNoMatchedPupil_MatchedPupilIsNullInDocument()
    {
        var (journey, config) = MakeSubmission();
        // MatchedPupil is not set (Remove journey)

        var doc = await CaptureDocument(journey, config);

        Assert.Null(doc.MatchedPupil);
    }

    [Fact]
    public async Task ConfirmRequestAsync_RadioAnswer_ResolvesLabel()
    {
        var question = new Question
        {
            Id = "reason",
            Type = QuestionType.Radio,
            Title = "Reason",
            Options = [new QuestionOption { Value = "opt-1", Label = "Opted Out" }]
        };
        var config = MakeConfig([new JourneyPage { Id = "reason", Questions = [question] }]);
        var journey = ValidJourney(
            history: ["reason"],
            answers: new() { ["reason"] = new QuestionAnswer { TextValue = "opt-1" } });

        var doc = await CaptureDocument(journey, config);

        Assert.Equal("Opted Out", doc.Answers[0].Value);
    }

    [Fact]
    public async Task ConfirmRequestAsync_DateAnswer_FormatsAsDDMMYYYY()
    {
        var question = MakeQuestion(QuestionType.Date, id: "dob");
        var config = MakeConfig([new JourneyPage { Id = "dob", Questions = [question] }]);
        var journey = ValidJourney(
            history: ["dob"],
            answers: new() { ["dob"] = new QuestionAnswer { DateValue = new DateAnswer { Day = 5, Month = 3, Year = 2010 } } });

        var doc = await CaptureDocument(journey, config);

        Assert.Equal("05/03/2010", doc.Answers[0].Value);
    }

    [Fact]
    public async Task ConfirmRequestAsync_RadioAnswer_RawValueIsOptionValue()
    {
        var question = new Question
        {
            Id = "reason",
            Type = QuestionType.Radio,
            Title = "Reason",
            Options = [new QuestionOption { Value = "opt-1", Label = "Opted Out" }]
        };
        var config = MakeConfig([new JourneyPage { Id = "reason", Questions = [question] }]);
        var journey = ValidJourney(
            history: ["reason"],
            answers: new() { ["reason"] = new QuestionAnswer { TextValue = "opt-1" } });

        var doc = await CaptureDocument(journey, config);

        Assert.Equal("opt-1", doc.Answers[0].RawValue);
        Assert.Equal("Opted Out", doc.Answers[0].Value);
    }

    [Fact]
    public async Task ConfirmRequestAsync_DateAnswer_RawValueIsIsoDate()
    {
        var question = MakeQuestion(QuestionType.Date, id: "dob");
        var config = MakeConfig([new JourneyPage { Id = "dob", Questions = [question] }]);
        var journey = ValidJourney(
            history: ["dob"],
            answers: new() { ["dob"] = new QuestionAnswer { DateValue = new DateAnswer { Day = 5, Month = 3, Year = 2010 } } });

        var doc = await CaptureDocument(journey, config);

        Assert.Equal("2010-03-05", doc.Answers[0].RawValue);
        Assert.Equal("05/03/2010", doc.Answers[0].Value);
    }

    // An optional Date question left blank is stored as 0/0/0. It must reach the Rules Engine as
    // no value (Unknown), not as "0000-00-00", which the mapper cannot parse.
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(5, 0, 2010)]
    public async Task ConfirmRequestAsync_IncompleteDateAnswer_HasNoValue(int day, int month, int year)
    {
        var question = MakeQuestion(QuestionType.Date, id: "dob");
        var config = MakeConfig([new JourneyPage { Id = "dob", Questions = [question] }]);
        var journey = ValidJourney(
            history: ["dob"],
            answers: new() { ["dob"] = new QuestionAnswer { DateValue = new DateAnswer { Day = day, Month = month, Year = year } } });

        var doc = await CaptureDocument(journey, config);

        Assert.Null(doc.Answers[0].RawValue);
        Assert.Null(doc.Answers[0].Value);
    }

    [Fact]
    public async Task ConfirmRequestAsync_AutocompleteAnswer_RawValueIsCode()
    {
        var question = MakeQuestion(QuestionType.Autocomplete, id: "country");
        var config = MakeConfig([new JourneyPage { Id = "country", Questions = [question] }]);
        var journey = ValidJourney(
            history: ["country"],
            answers: new() { ["country"] = new QuestionAnswer { TextValue = "France", CodeValue = "FR" } });

        var doc = await CaptureDocument(journey, config);

        Assert.Equal("FR", doc.Answers[0].RawValue);
        Assert.Equal("France", doc.Answers[0].Value);
    }

    [Fact]
    public async Task ConfirmRequestAsync_FreeTextAnswer_RawValueIsText()
    {
        var question = MakeQuestion(QuestionType.FreeText, id: "notes");
        var config = MakeConfig([new JourneyPage { Id = "notes", Questions = [question] }]);
        var journey = ValidJourney(
            history: ["notes"],
            answers: new() { ["notes"] = new QuestionAnswer { TextValue = "Some detail" } });

        var doc = await CaptureDocument(journey, config);

        Assert.Equal("Some detail", doc.Answers[0].RawValue);
    }

    [Theory]
    [InlineData("DfeNumber")]
    [InlineData("PermanentExclusionDfeNumber")]
    public async Task ConfirmRequestAsync_DfeNumberAnswer_IsSentAsSevenDigits(string validator)
    {
        // #920: Zendesk gets one form of a DfE number, the same as the school's own LAESTAB.
        var doc = await CaptureFreeTextAnswer("123/4567", validator);

        Assert.Equal("1234567", doc.Answers[0].Value);
        Assert.Equal("1234567", doc.Answers[0].RawValue);
    }

    [Fact]
    public async Task ConfirmRequestAsync_FreeTextAnswerWithSlash_IsNotChanged()
    {
        var doc = await CaptureFreeTextAnswer("Moved 01/09 to 123/4567", validator: null);

        Assert.Equal("Moved 01/09 to 123/4567", doc.Answers[0].Value);
        Assert.Equal("Moved 01/09 to 123/4567", doc.Answers[0].RawValue);
    }

    [Fact]
    public async Task ConfirmRequestAsync_AnswerWithOtherValidator_IsNotChanged()
    {
        var doc = await CaptureFreeTextAnswer("12/3", "Ncn");

        Assert.Equal("12/3", doc.Answers[0].Value);
    }

    private Task<RequestDocument> CaptureFreeTextAnswer(string text, string? validator)
    {
        var question = new Question { Id = "dfe", Type = QuestionType.FreeText, Title = "DfE number", Validator = validator };
        var config = MakeConfig([new JourneyPage { Id = "dfe", Questions = [question] }]);
        var journey = ValidJourney(
            history: ["dfe"],
            answers: new() { ["dfe"] = new QuestionAnswer { TextValue = text } });
        return CaptureDocument(journey, config);
    }

    [Fact]
    public async Task ConfirmRequestAsync_PupilNameTemplate_IsResolved()
    {
        var question = new Question { Id = "q1", Type = QuestionType.FreeText, Title = "Notes for {pupilName}" };
        var config = MakeConfig([new JourneyPage { Id = "p1", Questions = [question] }]);
        var journey = ValidJourney(history: ["p1"]);

        var doc = await CaptureDocument(journey, config);

        Assert.Equal("Notes for Jane Smith", doc.Answers[0].QuestionTitle);
    }

    [Fact]
    public async Task ConfirmRequestAsync_RequestTypeCode_IncludesReasonValue_WhenFlowResolvesOne()
    {
        var (journey, config) = MakeSubmission();
        _flowService.ResolveRequestTypeValue(config, Arg.Any<RequestState>()).Returns("pupil-died");

        var doc = await CaptureDocument(journey, config);

        Assert.Equal("Remove - pupil-died", doc.RequestTypeCode);
    }

    [Fact]
    public async Task ConfirmRequestAsync_RequestTypeCode_IsBarePrefix_WhenFlowResolvesNoValue()
    {
        var (journey, config) = MakeSubmission();
        _flowService.ResolveRequestTypeValue(config, Arg.Any<RequestState>()).Returns(string.Empty);

        var doc = await CaptureDocument(journey, config);

        Assert.Equal("Remove", doc.RequestTypeCode);
    }

    [Fact]
    public async Task ConfirmRequestAsync_SendsDocumentToRulesEngineQueue()
    {
        var (journey, config) = MakeSubmission();
        SetupConfig(config);

        await _sut.ConfirmRequestAsync(WindowId, journey);

        await _queueService.Received(1).EnqueueAsync(QueueOptions.RulesEngineQueue, Arg.Any<RequestDocument>());
    }

    [Fact]
    public async Task ConfirmRequestAsync_StampsRowWithSubmitterEmailThenPersistsJourney()
    {
        _currentUser.Email.Returns("submitter@education.gov.uk");
        var (journey, config) = MakeSubmission();
        SetupConfig(config);
        ChangeRequestData? captured = null;
        _requestRepository.UpsertAsync(Arg.Do<ChangeRequestData>(d => captured = d)).Returns(Guid.NewGuid());

        await _sut.ConfirmRequestAsync(WindowId, journey);

        // The ChangeRequests row is the single source of truth for the submitter email/time.
        Assert.Equal("submitter@education.gov.uk", captured!.SubmittedByEmail);
        await _requestStateBlobClient.Received(1).SaveAsync(WindowId, journey.ReferenceNumber!, journey);
    }

    // ── SaveDraftAsync ──────────────────────────────────────────────────────

    [Fact]
    public void RequestStatus_HasInProgressAndReadyToSubmitValues()
    {
        Assert.True(Enum.IsDefined(typeof(RequestStatus), RequestStatus.InProgress));
        Assert.True(Enum.IsDefined(typeof(RequestStatus), RequestStatus.ReadyToSubmit));
    }

    [Fact]
    public async Task SaveDraftAsync_WhenSessionIncomplete_Throws()
    {
        var journey = new RequestState(); // missing required fields

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _sut.SaveDraftAsync(WindowId, journey, RequestStatus.InProgress));
    }

    [Fact]
    public async Task SaveDraftAsync_WhenReferenceNumberMissing_Throws()
    {
        var journey = ValidJourney();
        journey.ReferenceNumber = null;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _sut.SaveDraftAsync(WindowId, journey, RequestStatus.InProgress));
    }

    [Fact]
    public async Task SaveDraftAsync_SavesBlobWithCorrectWindowIdAndReferenceNumber()
    {
        var journey = ValidJourney();

        await _sut.SaveDraftAsync(WindowId, journey, RequestStatus.InProgress);

        await _requestStateBlobClient.Received(1).SaveAsync(WindowId, journey.ReferenceNumber!, journey);
    }

    [Fact]
    public async Task SaveDraftAsync_UpsertsRecordWithPassedStatusAndCorrectReferenceNumber()
    {
        var journey = ValidJourney();

        await _sut.SaveDraftAsync(WindowId, journey, RequestStatus.InProgress);

        await _requestRepository.Received(1).UpsertAsync(Arg.Is<ChangeRequestData>(d =>
            d.ReferenceNumber == journey.ReferenceNumber &&
            d.Status == RequestStatus.InProgress));
    }

    [Fact]
    public async Task SaveDraftAsync_MapsCorrectPupilAndSchoolDetails()
    {
        var journey = ValidJourney();
        ChangeRequestData? captured = null;
        _requestRepository.UpsertAsync(Arg.Do<ChangeRequestData>(d => captured = d));

        await _sut.SaveDraftAsync(WindowId, journey, RequestStatus.ReadyToSubmit);

        Assert.Equal("Jane", captured!.PupilFirstname);
        Assert.Equal("Smith", captured.PupilSurname);
        Assert.Equal(journey.SelectedPupil!.Id, captured.PupilId);
        Assert.Equal("123123", captured.PupilUpn);
        Assert.Equal(100000L, captured.OrganisationUrn);
        Assert.Equal("Test User", captured.SubmittedByName);
        Assert.Equal(RequestStatus.ReadyToSubmit, captured.Status);
        Assert.Equal(RequestType.Amendment, captured.RequestType);
        // Config is null in this test so the description falls back to the WhatToChange prefix only
        Assert.Equal("Remove", captured.RequestTypeDescription);
    }

    // AmendmentType is the typed counterpart of the RequestTypeDescription prefix — it must be
    // carried from the journey rather than parsed back out of the display copy.
    [Theory]
    [InlineData(WhatToChange.Remove)]
    [InlineData(WhatToChange.Include)]
    [InlineData(WhatToChange.Merge)]
    public async Task SaveDraftAsync_SetsAmendmentTypeFromSelectedWhatToChange(WhatToChange whatToChange)
    {
        var journey = ValidJourney();
        journey.SelectedWhatToChange = whatToChange;
        ChangeRequestData? captured = null;
        _requestRepository.UpsertAsync(Arg.Do<ChangeRequestData>(d => captured = d));

        await _sut.SaveDraftAsync(WindowId, journey, RequestStatus.InProgress);

        Assert.Equal(whatToChange, captured!.AmendmentType);
    }

    // A ConfirmCorrect declaration is not an amendment, so it must leave the column null
    // rather than defaulting to the first enum member.
    [Fact]
    public async Task ConfirmDataCorrectAsync_LeavesAmendmentTypeNull()
    {
        ChangeRequestData? captured = null;
        _requestRepository.UpsertAsync(Arg.Do<ChangeRequestData>(d => captured = d));

        await _sut.ConfirmDataCorrectAsync(WindowId, "CYPMD_KS4June_ABC1234", DateTime.UtcNow.AddDays(20), Substitutions);

        Assert.Equal(RequestType.ConfirmCorrect, captured!.RequestType);
        Assert.Null(captured.AmendmentType);
    }

    [Theory]
    [InlineData(RequestStatus.InProgress)]
    [InlineData(RequestStatus.ReadyToSubmit)]
    public async Task SaveDraftAsync_ForwardsStatusToRepository(RequestStatus status)
    {
        var journey = ValidJourney();

        await _sut.SaveDraftAsync(WindowId, journey, status);

        await _requestRepository.Received(1).UpsertAsync(Arg.Is<ChangeRequestData>(d =>
            d.Status == status));
    }

    [Fact]
    public async Task SaveDraftAsync_RequestTypePrefixedWithWhatToChange()
    {
        var journey = ValidJourney();
        var config = MakeConfig([new JourneyPage { Id = "reason", Questions = [
            new Question { Id = "reason", Type = QuestionType.Radio, Title = "Reason",
                UseAsRequestType = true,
                Options = [new QuestionOption { Value = "perm-ex", Label = "Permanently excluded" }] }
        ]}]);
        journey.QuestionHistory = ["reason"];
        journey.QuestionAnswers["reason"] = new QuestionAnswer { TextValue = "perm-ex" };
        _flowService.GetConfigAsync(Arg.Any<WhatToChange>(), Arg.Any<CheckingWindowType>()).Returns(config);
        _flowService.ResolveRequestType(config, Arg.Any<RequestState>()).Returns("Permanently excluded");
        ChangeRequestData? captured = null;
        _requestRepository.UpsertAsync(Arg.Do<ChangeRequestData>(d => captured = d));

        await _sut.SaveDraftAsync(WindowId, journey, RequestStatus.InProgress);

        Assert.Equal(RequestType.Amendment, captured!.RequestType);
        Assert.Equal("Remove - Permanently excluded", captured.RequestTypeDescription);
    }

    [Fact]
    public async Task ConfirmDataCorrectAsync_WritesConfirmCorrectRequestType()
    {
        ChangeRequestData? captured = null;
        _requestRepository.UpsertAsync(Arg.Do<ChangeRequestData>(d => captured = d));

        await _sut.ConfirmDataCorrectAsync(WindowId, "REF999", new DateTime(2026, 6, 26, 17, 0, 0), Substitutions);

        Assert.Equal(RequestType.ConfirmCorrect, captured!.RequestType);
        Assert.Equal("Confirm Pupil Data Declaration", captured.RequestTypeDescription);
        Assert.Equal("test.user@education.gov.uk", captured.SubmittedByEmail);
    }

    [Fact]
    public async Task SaveDraftAsync_SavesBlobBeforeUpsertingRecord()
    {
        var journey = ValidJourney();
        var callOrder = new List<string>();
        _requestStateBlobClient.SaveAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<RequestState>())
            .Returns(_ => { callOrder.Add("blob"); return Task.CompletedTask; });
        _requestRepository.UpsertAsync(Arg.Any<ChangeRequestData>())
            .Returns(_ => { callOrder.Add("db"); return Guid.NewGuid(); });

        await _sut.SaveDraftAsync(WindowId, journey, RequestStatus.InProgress);

        Assert.Equal(["blob", "db"], callOrder);
    }

    // ── ResumeDraftAsync ────────────────────────────────────────────────────────

    [Fact]
    public async Task ResumeDraftAsync_ReturnsStateFromBlobClient()
    {
        StubOwningRow("REF001");
        var expected = new RequestState { ReferenceNumber = "REF001" };
        _requestStateBlobClient.GetAsync(WindowId, "REF001").Returns(expected);

        var result = await _sut.ResumeDraftAsync(WindowId, "REF001");

        Assert.Same(expected, result);
    }

    [Fact]
    public async Task ResumeDraftAsync_WhenDraftNotFound_ReturnsNull()
    {
        StubOwningRow("MISSING");
        _requestStateBlobClient.GetAsync(WindowId, "MISSING").Returns((RequestState?)null);

        var result = await _sut.ResumeDraftAsync(WindowId, "MISSING");

        Assert.Null(result);
    }

    [Fact]
    public async Task ResumeDraftAsync_WhenCallerOrgDoesNotOwnDraft_ReturnsNullWithoutReadingBlob()
    {
        // No ChangeRequests row for this org/reference → cross-tenant access attempt.
        _requestRepository.GetAmendmentRequestAsync(WindowId, 100000L, "REF001")
            .Returns((AmendmentRequestData?)null);

        var result = await _sut.ResumeDraftAsync(WindowId, "REF001");

        Assert.Null(result);
        await _requestStateBlobClient.DidNotReceive().GetAsync(Arg.Any<Guid>(), Arg.Any<string>());
    }

    // ── ConfirmRequestAsync — recipient routing ─────────────────────────────

    [Fact]
    public async Task ConfirmRequestAsync_DelegatesSubmissionNotification()
    {
        var (journey, config) = MakeSubmission();
        SetupConfig(config);

        await _sut.ConfirmRequestAsync(WindowId, journey);

        await _requestNotificationService.Received(1).NotifySubmissionConfirmedAsync(
            WindowId, journey.CheckingWindow.EndDate, journey.ReferenceNumber, Substitutions);
    }

    [Fact]
    public async Task SubmitRequestAsync_DoesNotSendSubmissionEmail()
    {
        var (journey, config) = MakeSubmission();
        SetupConfig(config);

        await _sut.SubmitRequestAsync(WindowId, journey);

        await _requestNotificationService.DidNotReceive()
            .NotifySubmissionConfirmedAsync(Arg.Any<Guid>(), Arg.Any<DateTime>(), Arg.Any<string>(), Arg.Any<EmailSubstitutions>());
    }

    [Fact]
    public async Task Submit_stamps_the_schools_laestab_on_the_request_row()
    {
        // AB#294553: the egress needs the school's establishment number for a new learner, and the
        // synthetic Add pupil has none — so the row carries the claim value from submit onward.
        var (journey, config) = MakeSubmission();
        SetupConfig(config);
        ChangeRequestData? captured = null;
        _requestRepository.UpsertAsync(Arg.Do<ChangeRequestData>(d => captured = d)).Returns(Guid.NewGuid());
        _currentUser.OrganisationLaestab.Returns("860/4070");

        await _sut.SubmitRequestAsync(WindowId, journey);

        Assert.Equal("860/4070", captured!.OrganisationLaestab);
    }

    [Fact]
    public async Task ConfirmRequestAsync_SavesJourneyBlobBeforeSendingEmail()
    {
        var (journey, config) = MakeSubmission();
        SetupConfig(config);

        await _sut.ConfirmRequestAsync(WindowId, journey);

        Received.InOrder(() =>
        {
            _requestStateBlobClient.SaveAsync(WindowId, Arg.Any<string>(), Arg.Any<RequestState>());
            _requestNotificationService.NotifySubmissionConfirmedAsync(
                WindowId, Arg.Any<DateTime>(), Arg.Any<string>(), Arg.Any<EmailSubstitutions>());
        });
    }

    // ── ConfirmDataCorrectAsync ─────────────────────────────────────────────

    [Fact]
    public async Task ConfirmDataCorrectAsync_DelegatesNotification()
    {
        var refNum = "CYPMD_KS4June_ABC1234";
        var endDate = new DateTime(2026, 6, 26, 17, 0, 0);

        await _sut.ConfirmDataCorrectAsync(WindowId, refNum, endDate, Substitutions);

        await _requestNotificationService.Received(1).NotifyDataCheckConfirmedAsync(endDate, refNum, Substitutions);
    }

    [Fact]
    public async Task ResumeDraftAsync_PassesWindowIdAndReferenceNumberToBlobClient()
    {
        StubOwningRow("REF001");
        _requestStateBlobClient.GetAsync(Arg.Any<Guid>(), Arg.Any<string>()).Returns((RequestState?)null);

        await _sut.ResumeDraftAsync(WindowId, "REF001");

        await _requestStateBlobClient.Received(1).GetAsync(WindowId, "REF001");
    }

    // Stubs a ChangeRequests row owned by the test's organisation (URN 100000) so the
    // org-scoping gate in ResumeDraftAsync passes and the blob read is reached.
    private void StubOwningRow(string referenceNumber) =>
        _requestRepository.GetAmendmentRequestAsync(WindowId, 100000L, referenceNumber)
            .Returns(new AmendmentRequestData
            {
                PupilFirstname = "Jane",
                PupilSurname = "Smith",
                RequestType = RequestType.Amendment,
                RequestTypeDescription = "Remove",
                Status = RequestStatus.InProgress,
                ReferenceNumber = referenceNumber
            });

    // ── DeleteAsync ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData(RequestStatus.InProgress)]
    [InlineData(RequestStatus.ReadyToSubmit)]
    public async Task DeleteAsync_WhenDraft_HardDeletesRowAndBlob(RequestStatus status)
    {
        _requestRepository.GetAmendmentRequestAsync(WindowId, 100000L, "REF001")
            .Returns(AmendmentRow(status, "Jane", "Smith"));

        var result = await _sut.DeleteAsync(WindowId, "REF001");

        Assert.True(result.WasHardDeleted);
        Assert.Equal("Jane Smith", result.PupilName);
        await _requestRepository.Received(1).DeleteAsync(WindowId, 100000L, "REF001");
        await _requestStateBlobClient.Received(1).DeleteAsync(WindowId, "REF001");
        await _requestRepository.DidNotReceive().WithdrawAsync(Arg.Any<Guid>(), Arg.Any<long>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DateTime>());
    }

    [Fact]
    public async Task DeleteAsync_WhenSubmitted_WithdrawsWithoutHardDelete()
    {
        _requestRepository.GetAmendmentRequestAsync(WindowId, 100000L, "REF001")
            .Returns(AmendmentRow(RequestStatus.Submitted, "Jane", "Smith"));
        _checkYourPupilDataService.GetCheckingWindowAsync(WindowId)
            .Returns(new CheckingWindowDto { Id = WindowId, Title = "KS4 June", KeyStage = KeyStages.KS4, CheckingWindowType = CheckingWindowType.KS4June, StartDate = DateTime.UtcNow, EndDate = new(2026, 6, 26, 17, 0, 0) });

        var result = await _sut.DeleteAsync(WindowId, "REF001");

        Assert.False(result.WasHardDeleted);
        await _requestRepository.Received(1).WithdrawAsync(Arg.Is<Guid>(g => g == WindowId), Arg.Is<long>(l => l == 100000L), Arg.Is<string>(s => s == "REF001"), Arg.Any<string>(), Arg.Any<DateTime>());
        await _requestRepository.DidNotReceive().DeleteAsync(WindowId, 100000L, "REF001");
        await _requestStateBlobClient.DidNotReceive().DeleteAsync(WindowId, "REF001");
    }

    [Fact]
    public async Task DeleteAsync_WhenSubmitted_PassesCurrentUserEmailAndUtcNowToWithdrawAsync()
    {
        _currentUser.Email.Returns("withdrew@education.gov.uk");
        var before = DateTime.UtcNow;
        _requestRepository.GetAmendmentRequestAsync(WindowId, 100000L, "REF001")
            .Returns(AmendmentRow(RequestStatus.Submitted, "Jane", "Smith"));
        _checkYourPupilDataService.GetCheckingWindowAsync(WindowId)
            .Returns(new CheckingWindowDto { Id = WindowId, Title = "KS4 June", KeyStage = KeyStages.KS4, CheckingWindowType = CheckingWindowType.KS4June, StartDate = DateTime.UtcNow, EndDate = new(2026, 6, 26, 17, 0, 0) });

        await _sut.DeleteAsync(WindowId, "REF001");

        await _requestRepository.Received(1).WithdrawAsync(
            Arg.Is<Guid>(g => g == WindowId),
            Arg.Is<long>(l => l == 100000L),
            Arg.Is<string>(s => s == "REF001"),
            Arg.Is<string>(e => e == "withdrew@education.gov.uk"),
            Arg.Is<DateTime>(d => d >= before && d <= DateTime.UtcNow));
    }

    private static AmendmentRequestData AmendmentRow(RequestStatus status, string first, string surname) =>
        new()
        {
            PupilFirstname = first,
            PupilSurname = surname,
            RequestType = RequestType.Amendment,
            RequestTypeDescription = "Remove",
            Status = status,
            ReferenceNumber = "REF001"
        };

    [Fact]
    public async Task DeleteAsync_WhenAmendment_DelegatesAmendmentWithdrawnNotification()
    {
        _requestRepository.GetAmendmentRequestAsync(WindowId, 100000L, "REF001")
            .Returns(AmendmentRow(RequestStatus.Submitted, "Jane", "Smith"));
        _checkYourPupilDataService.GetCheckingWindowAsync(WindowId)
            .Returns(new CheckingWindowDto { Id = WindowId, Title = "KS4 June", KeyStage = KeyStages.KS4, CheckingWindowType = CheckingWindowType.KS4June, StartDate = DateTime.UtcNow, EndDate = new(2026, 6, 26, 17, 0, 0) });

        await _sut.DeleteAsync(WindowId, "REF001");

        await _requestNotificationService.Received(1).NotifyAmendmentWithdrawnAsync("REF001", new(2026, 6, 26, 17, 0, 0), Substitutions);
    }

    [Fact]
    public async Task DeleteAsync_WhenConfirmCorrect_DelegatesDataCheckWithdrawnNotification()
    {
        var confirmCorrectRow = new AmendmentRequestData
        {
            PupilFirstname = "Jane",
            PupilSurname = "Smith",
            RequestType = RequestType.ConfirmCorrect,
            RequestTypeDescription = "Confirm Pupil Data Declaration",
            Status = RequestStatus.Submitted,
            ReferenceNumber = "REF001"
        };
        _requestRepository.GetAmendmentRequestAsync(WindowId, 100000L, "REF001")
            .Returns(confirmCorrectRow);
        _checkYourPupilDataService.GetCheckingWindowAsync(WindowId)
            .Returns(new CheckingWindowDto { Id = WindowId, Title = "KS4 June", KeyStage = KeyStages.KS4, CheckingWindowType = CheckingWindowType.KS4June, StartDate = DateTime.UtcNow, EndDate = new(2026, 6, 26, 17, 0, 0) });

        await _sut.DeleteAsync(WindowId, "REF001");

        await _requestNotificationService.Received(1).NotifyDataCheckWithdrawnAsync("REF001", new(2026, 6, 26, 17, 0, 0), Substitutions);
    }

    // ── School-aware email deadlines ────────────────────────────────────────
    //
    // The emails quote the signed-in school's end for the request's own exercise (from the exercise
    // rows, not the window's end): the extension's for the school it names, the exercise's own for
    // any other. The fixtures set the window's end explicitly.

    private static readonly DateTime ExerciseEnd = new(2026, 6, 26, 17, 0, 0);
    private static readonly DateTime ExtensionEnd = new(2026, 7, 31, 17, 0, 0);

    private static List<Application.WindowManagement.CheckingExerciseDto> PupilDataWithExtension() =>
    [
        new()
        {
            Id = Guid.NewGuid(),
            ExerciseType = CheckingExerciseType.PupilData,
            StartDate = new DateTime(2026, 6, 1),
            EndDate = ExerciseEnd,
            IsEnabled = true,
            Extensions =
            [
                new Application.WindowManagement.CheckingExerciseExtensionDto
                {
                    Id = Guid.NewGuid(), EndDate = ExtensionEnd, Laestabs = ["9334290"]
                }
            ]
        }
    ];

    [Theory]
    [InlineData("933/4290", true)]
    [InlineData("860/4070", false)]
    public async Task ConfirmRequestAsync_EmailQuotesTheSignedInSchoolsExerciseEnd(string laestab, bool named)
    {
        _currentUser.OrganisationLaestab.Returns(laestab);
        var (journey, config) = MakeSubmission();
        journey.CheckingWindow = new CheckingWindowDto
        {
            Id = WindowId, Title = "KS4 June", KeyStage = KeyStages.KS4, CheckingWindowType = CheckingWindowType.KS4June,
            StartDate = new DateTime(2026, 6, 1), EndDate = ExtensionEnd, Exercises = PupilDataWithExtension()
        };
        SetupConfig(config);

        await _sut.ConfirmRequestAsync(WindowId, journey);

        await _requestNotificationService.Received(1).NotifySubmissionConfirmedAsync(
            WindowId, named ? ExtensionEnd : ExerciseEnd, journey.ReferenceNumber!, Substitutions);
    }

    [Theory]
    [InlineData("933/4290", true)]
    [InlineData("860/4070", false)]
    public async Task DeleteAsync_WithdrawalEmailQuotesTheSignedInSchoolsPupilDataEnd(string laestab, bool named)
    {
        _currentUser.OrganisationLaestab.Returns(laestab);
        _requestRepository.GetAmendmentRequestAsync(WindowId, 100000L, "REF001")
            .Returns(AmendmentRow(RequestStatus.Submitted, "Jane", "Smith"));
        _checkYourPupilDataService.GetCheckingWindowAsync(WindowId).Returns(new CheckingWindowDto
        {
            Id = WindowId, Title = "KS4 June", KeyStage = KeyStages.KS4, CheckingWindowType = CheckingWindowType.KS4June,
            StartDate = new DateTime(2026, 6, 1), EndDate = ExtensionEnd, Exercises = PupilDataWithExtension()
        });

        await _sut.DeleteAsync(WindowId, "REF001");

        await _requestNotificationService.Received(1).NotifyAmendmentWithdrawnAsync(
            "REF001", named ? ExtensionEnd : ExerciseEnd, Substitutions);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private async Task<RequestDocument> CaptureDocument(RequestState journey, QuestionFlowConfig config)
    {
        SetupConfig(config);
        RequestDocument? captured = null;
        await _queueService.EnqueueAsync(Arg.Any<string>(), Arg.Do<RequestDocument>(d => captured = d));

        await _sut.ConfirmRequestAsync(WindowId, journey);

        return captured!;
    }

    private void SetupConfig(QuestionFlowConfig config) =>
        _flowService.GetConfigAsync(Arg.Any<WhatToChange>(), Arg.Any<CheckingWindowType>()).Returns(config);

    private static RequestState ValidJourney(
        List<string>? history = null,
        Dictionary<string, QuestionAnswer>? answers = null)
    {
        var state = new RequestState
        {
            SelectedWhatToChange = WhatToChange.Remove,
            CheckingWindow = new CheckingWindowDto
            {
                Id = Guid.NewGuid(),
                Title = "KS4 June",
                KeyStage = KeyStages.KS4,
                CheckingWindowType = CheckingWindowType.KS4June,
                StartDate = DateTime.UtcNow.AddDays(-10),
                EndDate = DateTime.UtcNow.AddDays(20)
            },
            ReferenceNumber = "CYPMD_KS4June_ABC1234",
            QuestionHistory = history ?? [],
            QuestionAnswers = answers ?? new()
        };
        state.SelectedPupil = new PupilDto
        {
            Id = Guid.NewGuid(),
            Firstname = "Jane",
            Surname = "Smith",
            Sex = "F",
            DateOfBirth = "01/01/2010",
            Age = 16,
            Cypmd_Id = "CYPMD123",
            Identifier = "123123"
        };
        return state;
    }

    private static (RequestState journey, QuestionFlowConfig config) MakeSubmission()
    {
        var config = MakeConfig([
            new JourneyPage { Id = "reason", Questions = [MakeQuestion(QuestionType.Radio)] }
        ]);
        return (ValidJourney(history: ["reason"]), config);
    }

    private static QuestionFlowConfig MakeConfig(List<JourneyPage> pages) =>
        new() { FirstPageId = pages[0].Id, Pages = pages };

    private static Question MakeQuestion(QuestionType type, string id = "q1") =>
        new() { Id = id, Type = type, Title = "My question" };
}
