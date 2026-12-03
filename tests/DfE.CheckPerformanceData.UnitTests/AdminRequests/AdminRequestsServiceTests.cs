using DfE.CheckPerformanceData.Application.FileStorage;
using DfE.CheckPerformanceData.Application.Journey;
using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Application.RequestSubmission;
using DfE.CheckPerformanceData.Application.RulesEngine;
using DfE.CheckPerformanceData.Application.AdminRequests;
using DfE.CheckPerformanceData.Application.WindowManagement;
using DfE.CheckPerformanceData.Application.ZendeskClient;
using DfE.CheckPerformanceData.Domain.Enums;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.AdminRequests;

// The admin requests page is scoped to ONE checking window and filterable by that window's
// checking exercises. A service-wide list of every request in every window could not answer the
// question an admin actually has, which is always about one window.
public class AdminRequestsServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 19, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid WindowId = Guid.Parse("77777777-7777-7777-7777-777777777777");

    private readonly IAdminRequestsRepository _repository =
        Substitute.For<IAdminRequestsRepository>();
    private readonly IRequestStateBlobClient _requestStateBlobClient =
        Substitute.For<IRequestStateBlobClient>();
    private readonly IQuestionFlowService _flowService =
        Substitute.For<IQuestionFlowService>();
    private readonly IQueueService _queueService =
        Substitute.For<IQueueService>();
    private readonly IWindowService _windowService =
        Substitute.For<IWindowService>();
    private readonly IZendeskTicketLinks _ticketLinks =
        Substitute.For<IZendeskTicketLinks>();
    private readonly IRequestBlobClient _requestBlobClient =
        Substitute.For<IRequestBlobClient>();
    private readonly IFileStorageService _fileStorage =
        Substitute.For<IFileStorageService>();
    private readonly AdminRequestsService _sut;

    public AdminRequestsServiceTests()
    {
        _repository.GetForWindowAsync(
                Arg.Any<Guid>(), Arg.Any<CheckingExerciseType?>(), Arg.Any<CancellationToken>())
            .Returns([]);
        _ticketLinks.TicketUrl(Arg.Any<string?>()).Returns((string?)null);

        _sut = new AdminRequestsService(
            _repository, _windowService, _ticketLinks, _requestBlobClient, _fileStorage);
    }

    private sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static CheckingExerciseDto Exercise(CheckingExerciseType type, int sortOrder) => new()
    {
        Id = Guid.NewGuid(),
        ExerciseType = type,
        StartDate = new DateTime(2026, 6, 1),
        EndDate = new DateTime(2026, 7, 1),
        TabOrder = sortOrder
    };

    // A 16-19 shaped window, whose two exercises are deliberately declared out of SortOrder so the
    // ordering assertion below is not passing by accident.
    private void SetupWindow(params CheckingExerciseDto[] exercises) =>
        _windowService.GetByIdAsync(WindowId, Arg.Any<CancellationToken>()).Returns(new CheckingWindowDto
        {
            Id = WindowId,
            Title = "16 to 19 2026",
            KeyStage = KeyStages.Post16,
            CheckingWindowType = CheckingWindowType.Post16,
            StartDate = new DateTime(2026, 6, 1),
            EndDate = new DateTime(2026, 7, 1),
            Exercises = [.. exercises]
        });

    [Fact]
    public async Task GetForWindowAsync_IsNullWhenNoWindowHasThatId()
    {
        // The caller reaches this from a URL, so a stale or hand-typed id must not 500.
        _windowService.GetByIdAsync(WindowId, Arg.Any<CancellationToken>())
            .Returns((CheckingWindowDto?)null);

        Assert.Null(await _sut.GetForWindowAsync(WindowId, null, CancellationToken.None));
    }

    [Fact]
    public async Task GetForWindowAsync_AsksTheRepositoryForThatWindowOnly()
    {
        SetupWindow(Exercise(CheckingExerciseType.PupilData, 0));

        await _sut.GetForWindowAsync(WindowId, null, CancellationToken.None);

        await _repository.Received(1).GetForWindowAsync(WindowId, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetForWindowAsync_OffersTheWindowsOwnExercisesInSortOrder()
    {
        SetupWindow(
            Exercise(CheckingExerciseType.ResultsEnquiry, 1),
            Exercise(CheckingExerciseType.PupilData, 0));

        var result = await _sut.GetForWindowAsync(WindowId, null, CancellationToken.None);

        Assert.Equal(
            [CheckingExerciseType.PupilData, CheckingExerciseType.ResultsEnquiry],
            result!.Exercises);
    }

    [Fact]
    public async Task GetForWindowAsync_PassesTheSelectedExerciseToTheRepository()
    {
        SetupWindow(
            Exercise(CheckingExerciseType.PupilData, 0),
            Exercise(CheckingExerciseType.ResultsEnquiry, 1));

        var result = await _sut.GetForWindowAsync(
            WindowId, CheckingExerciseType.ResultsEnquiry, CancellationToken.None);

        Assert.Equal(CheckingExerciseType.ResultsEnquiry, result!.SelectedExercise);
        await _repository.Received(1).GetForWindowAsync(
            WindowId, CheckingExerciseType.ResultsEnquiry, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetForWindowAsync_DropsAFilterForAnExerciseTheWindowDoesNotRun()
    {
        // Honouring it would show an empty table that reads as "no requests" when the truthful
        // answer is "this window has no results enquiry" — and the option was never offered.
        SetupWindow(Exercise(CheckingExerciseType.PupilData, 0));

        var result = await _sut.GetForWindowAsync(
            WindowId, CheckingExerciseType.ResultsEnquiry, CancellationToken.None);

        Assert.Null(result!.SelectedExercise);
        await _repository.Received(1).GetForWindowAsync(WindowId, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetForWindowAsync_ReturnsRepositoryRowsAndTheWindowTitle()
    {
        SetupWindow(Exercise(CheckingExerciseType.PupilData, 0));
        var rows = new List<AdminRequestRow>
        {
            new()
            {
                ReferenceNumber = "ABC-123",
                OrganisationUrn = 123456,
                PupilFirstname = "Ada",
                PupilSurname = "Lovelace",
                RequestTypeDescription = "Remove pupil",
                Status = RequestStatus.Submitted,
                SubmittedByName = "Head Teacher",
                Submitted = new DateTime(2026, 6, 18, 14, 0, 0),
                Outcome = DecisionStatus.Scrutiny,
                MatchedRule = "SCRUTINY-1",
                DecidedAtUtc = new DateTime(2026, 6, 18, 15, 0, 0, DateTimeKind.Utc)
            }
        };
        _repository.GetForWindowAsync(WindowId, null, Arg.Any<CancellationToken>()).Returns(rows);

        var result = await _sut.GetForWindowAsync(WindowId, null, CancellationToken.None);

        Assert.Equal(rows, result!.Rows);
        Assert.Equal("16 to 19 2026", result.WindowTitle);
        Assert.Equal(WindowId, result.WindowId);
    }

    [Fact]
    public async Task GetForWindowAsync_LinksEachRowToItsZendeskTicket()
    {
        SetupWindow(Exercise(CheckingExerciseType.PupilData, 0));
        _repository.GetForWindowAsync(WindowId, null, Arg.Any<CancellationToken>()).Returns(
        [
            new AdminRequestRow
            {
                ReferenceNumber = "ABC-123",
                OrganisationUrn = 123456,
                RequestTypeDescription = "Remove pupil",
                Status = RequestStatus.Submitted,
                SubmittedByName = "Head Teacher",
                Submitted = new DateTime(2026, 6, 18, 14, 0, 0),
                CrmId = "91568"
            }
        ]);
        _ticketLinks.TicketUrl("91568").Returns("https://esfa.zendesk.com/agent/tickets/91568");

        var result = await _sut.GetForWindowAsync(WindowId, null, CancellationToken.None);

        Assert.Equal("https://esfa.zendesk.com/agent/tickets/91568", Assert.Single(result!.Rows).ZendeskTicketUrl);
    }

    // ── #882 request details page ────────────────────────────────────────────────────

    private const string Reference = "CYPMD_KS4June_TEST01";

    private static AdminRequestDetails Details() => new()
    {
        WindowId = WindowId,
        ReferenceNumber = Reference,
        RequestTypeDescription = "Remove a pupil",
        Status = RequestStatus.Submitted,
        SubmittedByName = "Test User",
        Submitted = new DateTime(2026, 11, 18, 9, 0, 0, DateTimeKind.Utc),
        OrganisationUrn = 100001,
        CrmId = "123"
    };

    private static RequestDocument Document(params FileRecord[] files) => new()
    {
        ChangeRequestId = Guid.NewGuid(),
        ReferenceNumber = Reference,
        SubmittedBy = new UserDetails { UserId = "u1", DisplayName = "Test User" },
        CheckingWindowType = "KS4June",
        RequestTypeCode = "Remove - other",
        School = new SchoolDetails { Urn = "100001", Name = "Test School" },
        Pupil = new PupilDetails
        {
            Id = "p1", CypmdId = "1", Firstname = "Test", Surname = "Pupil",
            DateOfBirth = "01/01/2010", Sex = "F", Age = 16, Upn = "A000000000000"
        },
        Answers =
        [
            new AnswerRecord
            {
                QuestionId = "evidence", QuestionTitle = "Upload files", Type = "FileUpload", Files = [.. files]
            }
        ]
    };

    private static FileRecord StoredFile(string stored, string original) => new()
    {
        OriginalFileName = original, StoredFileName = stored, PageCount = 1, FileSizeBytes = 10
    };

    private void SetupRequest(RequestDocument? document)
    {
        _repository.GetDetailsAsync(WindowId, Reference, Arg.Any<CancellationToken>()).Returns(Details());
        _requestBlobClient.GetRequestAsync(WindowId, Reference).Returns(document);
    }

    [Fact]
    public async Task GetDetailsAsync_IsNullWhenTheWindowHasNoSuchRequest()
    {
        _repository.GetDetailsAsync(WindowId, Reference, Arg.Any<CancellationToken>())
            .Returns((AdminRequestDetails?)null);

        Assert.Null(await _sut.GetDetailsAsync(WindowId, Reference, CancellationToken.None));
        await _requestBlobClient.DidNotReceiveWithAnyArgs().GetRequestAsync(default, default!);
    }

    [Fact]
    public async Task GetDetailsAsync_AddsTheTicketLinkAndTheDocument()
    {
        var document = Document();
        SetupRequest(document);
        _ticketLinks.TicketUrl("123").Returns("https://example.test/agent/tickets/123");

        var details = await _sut.GetDetailsAsync(WindowId, Reference, CancellationToken.None);

        Assert.NotNull(details);
        Assert.Equal("https://example.test/agent/tickets/123", details.ZendeskTicketUrl);
        Assert.Same(document, details.Document);
    }

    [Fact]
    public async Task GetDetailsAsync_KeepsTheDatabaseFields_WhenTheDocumentIsMissing()
    {
        SetupRequest(null);

        var details = await _sut.GetDetailsAsync(WindowId, Reference, CancellationToken.None);

        Assert.NotNull(details);
        Assert.Equal(Reference, details.ReferenceNumber);
        Assert.Null(details.Document);
    }

    [Fact]
    public async Task GetDetailsAsync_ExplainsTheStoredTrace()
    {
        var trace = new DecisionTrace(
        [
            new BranchTrace("OW", TraceResult.True,
                [new ConditionTrace(TraceOperator.Otherwise, null, [], null, TraceResult.True)], DecisionStatus.Scrutiny, IsDefault: true),
        ]);
        _repository.GetDetailsAsync(WindowId, Reference, Arg.Any<CancellationToken>())
            .Returns(Details() with { DecisionTrace = DecisionTraceJson.Serialize(trace) });

        var details = await _sut.GetDetailsAsync(WindowId, Reference, CancellationToken.None);

        Assert.NotNull(details?.Explanation);
        Assert.Equal("OW", Assert.Single(details.Explanation.Rules).RuleId);
    }

    [Fact]
    public async Task GetDetailsAsync_NarratesTheStoredTrace_WithTheAnswersFromTheDocument()
    {
        // #995: the stored trace keeps each rule's status and each condition's reason, so the
        // plain-English text can say what the closest rule could have done.
        var trace = new DecisionTrace(
        [
            new BranchTrace("ACC", TraceResult.Unknown,
                [new ConditionTrace(TraceOperator.OfficialLanguageIs, "countryOfOrigin", ["English"],
                    new TraceValue(TraceValueKind.Known, "\"WS\""), TraceResult.Unknown, Negated: true,
                    Reason: TraceReason.CountryNotInLookup)],
                DecisionStatus.AutoApproved),
            new BranchTrace("DEF", TraceResult.True,
                [new ConditionTrace(TraceOperator.Otherwise, null, [], null, TraceResult.True)], DecisionStatus.Scrutiny, IsDefault: true),
        ]);
        var document = Document();
        document.Answers.Add(new AnswerRecord
        {
            QuestionId = "country-originally-from", QuestionTitle = "Which country?", Type = "Autocomplete", Value = "Samoa"
        });
        SetupRequest(document);
        _repository.GetDetailsAsync(WindowId, Reference, Arg.Any<CancellationToken>())
            .Returns(Details() with { DecisionTrace = DecisionTraceJson.Serialize(trace), Outcome = DecisionStatus.Scrutiny });

        var details = await _sut.GetDetailsAsync(WindowId, Reference, CancellationToken.None);

        Assert.NotNull(details?.Narrative);
        Assert.Equal("The closest rule could have approved it. It did not apply because:", details.Narrative.ReasonsIntro);
        Assert.Equal(
            ["Samoa is not in the country language list, so the rule cannot tell if English is an official language there."],
            details.Narrative.Reasons);
    }

    [Fact]
    public async Task GetDetailsAsync_HasNoExplanation_WhenTheStoredTraceCannotBeRead()
    {
        _repository.GetDetailsAsync(WindowId, Reference, Arg.Any<CancellationToken>())
            .Returns(Details() with { DecisionTrace = "R1 → false" });

        var details = await _sut.GetDetailsAsync(WindowId, Reference, CancellationToken.None);

        Assert.NotNull(details);
        Assert.Null(details.Explanation);
    }

    [Fact]
    public async Task GetRequestDocumentJsonAsync_ReturnsIndentedJson()
    {
        SetupRequest(Document());

        var json = await _sut.GetRequestDocumentJsonAsync(WindowId, Reference, CancellationToken.None);

        Assert.Contains($"\"ReferenceNumber\": \"{Reference}\"", json);
    }

    [Fact]
    public async Task GetRequestDocumentJsonAsync_IsNullWhenTheDocumentIsMissing()
    {
        SetupRequest(null);

        Assert.Null(await _sut.GetRequestDocumentJsonAsync(WindowId, Reference, CancellationToken.None));
    }

    [Fact]
    public async Task GetEvidenceAsync_ServesAListedFile_UnderItsOriginalName()
    {
        SetupRequest(Document(StoredFile("stored-1", "Evidence.pdf")));
        _fileStorage.GetAsync(WindowId, "stored-1").Returns([1, 2, 3]);

        var file = await _sut.GetEvidenceAsync(WindowId, Reference, "stored-1", CancellationToken.None);

        Assert.NotNull(file);
        Assert.Equal("Evidence.pdf", file.FileName);
        Assert.Equal([1, 2, 3], file.Content);
    }

    [Fact]
    public async Task GetEvidenceAsync_RefusesAFileTheRequestDoesNotList()
    {
        // A stored file name from another request must not be readable through this request.
        SetupRequest(Document(StoredFile("stored-1", "Evidence.pdf")));

        var file = await _sut.GetEvidenceAsync(WindowId, Reference, "stored-2", CancellationToken.None);

        Assert.Null(file);
        await _fileStorage.DidNotReceiveWithAnyArgs().GetAsync(default, default!);
    }
}
