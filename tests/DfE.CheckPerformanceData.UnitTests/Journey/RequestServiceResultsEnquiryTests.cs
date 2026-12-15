using System.Text.RegularExpressions;
using System.Threading;
using DfE.CheckPerformanceData.Application.CheckYourPupilData;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Impersonation;
using DfE.CheckPerformanceData.Application.Journey;
using DfE.CheckPerformanceData.Application.LandingPage;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Application.RequestSubmission;
using DfE.CheckPerformanceData.Application.ResultsEnquiry;
using DfE.CheckPerformanceData.Application.RulesEngine;
using DfE.CheckPerformanceData.Domain.Enums;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using CheckingExerciseService = DfE.CheckPerformanceData.Application.WindowManagement.CheckingExerciseService;

namespace DfE.CheckPerformanceData.Application.UnitTests.Journey;

// AB#296648: submitting a results enquiry.
//
// An enquiry drops into ChangeRequests and saves its journey JSON exactly as a pupil change request
// does, and (AB#301974) dispatches exactly one RequestDocument to the Zendesk queue at submit time —
// the readable request-type description plus a synthetic challenged-result / challenged-qualification
// answer block (FR-003), because QAN / syllabus / session / grade live on the journey, not in
// QuestionAnswers. The enqueue site is SubmitResultsEnquiryAsync and nowhere else.
public sealed class RequestServiceResultsEnquiryTests
{
    private static readonly Guid WindowId = Guid.Parse("6C2E1F4A-9B7D-4E38-8A15-3D9C2B4E7F01");
    private static readonly Guid UserId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid ChangeRequestId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private readonly IQuestionFlowService _flowService = Substitute.For<IQuestionFlowService>();
    private readonly IRequestStateBlobClient _stateBlob = Substitute.For<IRequestStateBlobClient>();
    private readonly IRequestBlobClient _requestBlob = Substitute.For<IRequestBlobClient>();
    private readonly IRequestRepository _repository = Substitute.For<IRequestRepository>();
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();
    private readonly IEstablishmentViewContext _establishmentViewContext = Substitute.For<IEstablishmentViewContext>();
    private readonly IQueueService _queue = Substitute.For<IQueueService>();
    private readonly IRequestNotificationService _notifications = Substitute.For<IRequestNotificationService>();
    private readonly ICheckYourPupilDataService _pupilData = Substitute.For<ICheckYourPupilDataService>();
    private readonly ILogger<RequestService> _logger = Substitute.For<ILogger<RequestService>>();
    private readonly RequestService _sut;

    public RequestServiceResultsEnquiryTests()
    {
        _currentUser.UserId.Returns(UserId.ToString());
        _currentUser.OrganisationUrn.Returns("142313");
        _currentUser.OrganisationLaestab.Returns("860/4070");
        _establishmentViewContext.OrganisationUrn.Returns("142313");
        _currentUser.DisplayName.Returns("Ada Editor");
        _currentUser.Email.Returns("ada@school.test");
        _repository.UpsertAsync(Arg.Any<ChangeRequestData>()).Returns(ChangeRequestId);
        _flowService.GetConfigAsync(
            Arg.Any<WhatToChange>(),
            Arg.Any<CheckingWindowType>())
            .Returns(new QuestionFlowConfig { FirstPageId = "cohort-scope", Pages = [] });

        _sut = new RequestService(
            _flowService, _stateBlob, _requestBlob, _repository, _currentUser,
            _logger, _queue, _notifications, _pupilData,
            new CheckingExerciseService(TimeProvider.System), null, null, _establishmentViewContext);
    }

    private static ResultRecord Result() => new()
    {
        CypmdId = "1596410810", Qan = "60180882", QualificationName = "GCSE (9-1) Art&Des : Fine Art",
        SyllabusCode = "1AD0", Session = "S2024", Grade = "9", SourceFile = ResultsFileTags.Post16Main
    };

    private static RequestState Journey(bool cohortWide = true, string? additionalInfo = null) => new()
    {
        SelectedWhatToChange = WhatToChange.IncorrectGrade,
        CheckingWindow = new CheckingWindowDto
        {
            Title = "16 to 19 2026", KeyStage = KeyStages.Post16,
            CheckingWindowType = CheckingWindowType.Post16,
            StartDate = new DateTime(2026, 10, 1), EndDate = new DateTime(2027, 3, 31)
        },
        ReferenceNumber = "CYPMD_16to19_RE_4F9C2A1",
        SelectedPupilId = Guid.NewGuid().ToString(),
        SelectedPupil = new PupilDto
        {
            Id = Guid.Parse("33333333-3333-3333-3333-333333333333"),
            Firstname = "Billy", Surname = "B", Sex = "M", DateOfBirth = "12/03/2007",
            Age = 19, Cypmd_Id = "1596410810", Identifier = "9900000001"
        },
        SelectedResult = Result(),
        QuestionAnswers = new Dictionary<string, QuestionAnswer>
        {
            ["q-cohort-scope"] = new() { TextValue = cohortWide ? "yes" : "no" },
            ["q-cohort-count"] = new() { TextValue = cohortWide ? "10" : null },
            ["q-revised-grade"] = new() { TextValue = "U" },
            ["q-additional-info"] = new() { TextValue = additionalInfo }
        },
        QuestionHistory = ["cohort-scope", "select-result", "grade-details", "additional-info"]
    };

    // ── The reference number ─────────────────────────────────────────────────

    [Fact]
    public void The_enquiry_reference_follows_the_agreed_format()
    {
        // Decided: CYPMD_16to19_RE_{7 hex}. The mockup's "3014023_RE10005" was confirmed illustrative.
        var reference = new JourneyValidationService().GenerateEnquiryReference(CheckingWindowType.Post16);

        Assert.Matches(new Regex("^CYPMD_16to19_RE_[0-9A-F]{7}$"), reference);
    }

    [Theory]
    [InlineData(CheckingWindowType.Post16, "16to19")]
    [InlineData(CheckingWindowType.KS4Autumn, "KS4")]
    [InlineData(CheckingWindowType.KS4June, "KS4June")]
    [InlineData(null, "Unknown")]
    public void The_enquiry_reference_names_the_key_stage_of_the_window(CheckingWindowType? windowType, string segment)
    {
        var reference = new JourneyValidationService().GenerateEnquiryReference(windowType);

        Assert.Matches(new Regex($"^CYPMD_{segment}_RE_[0-9A-F]{{7}}$"), reference);
    }

    [Fact]
    public void Enquiry_references_are_unique()
    {
        var service = new JourneyValidationService();

        var references = Enumerable.Range(0, 200).Select(_ => service.GenerateEnquiryReference(CheckingWindowType.Post16)).ToHashSet();

        Assert.Equal(200, references.Count);
    }

    [Fact]
    public void An_enquiry_reference_is_distinguishable_from_an_amendment_reference()
    {
        // Support staff read these aloud; "RE" is how they tell an enquiry from an amendment.
        var service = new JourneyValidationService();

        Assert.Contains("_RE_", service.GenerateEnquiryReference(CheckingWindowType.Post16));
        Assert.DoesNotContain("_RE_", service.GenerateReference(CheckingWindowType.Post16));
    }

    // ── Persistence ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Submitting_stores_a_results_enquiry_row()
    {
        await _sut.SubmitResultsEnquiryAsync(WindowId, Journey());

        await _repository.Received(1).UpsertAsync(Arg.Is<ChangeRequestData>(d =>
            d.WindowId == WindowId &&
            d.ReferenceNumber == "CYPMD_16to19_RE_4F9C2A1" &&
            d.RequestType == RequestType.ResultsEnquiry &&
            d.AmendmentType == WhatToChange.IncorrectGrade &&
            d.Status == RequestStatus.Submitted));
    }

    // #536: an enquiry is queued for its ticket at submit and never passes the Rules Engine, so
    // its row is written TicketQueued with a Scrutiny decision in the same write that creates it —
    // before the enqueue, so a worker that takes the message at once can claim the row.
    [Fact]
    public async Task Submitting_writes_the_row_queued_with_scrutiny_before_it_enqueues()
    {
        await _sut.SubmitResultsEnquiryAsync(WindowId, Journey());

        Received.InOrder(() =>
        {
            _repository.UpsertAsync(Arg.Is<ChangeRequestData>(d =>
                d.RequestType == RequestType.ResultsEnquiry &&
                d.ProcessingStatus == ProcessingStatus.TicketQueued &&
                d.Outcome == DecisionStatus.Scrutiny));
            _queue.EnqueueAsync(QueueOptions.ZendeskQueue, Arg.Any<RequestDocument>(), Arg.Any<CancellationToken>());
        });
    }

    // A window restore sends this saved copy again when the worker dropped the message while the
    // window was deleted. The message goes first: the row is already TicketQueued, and a failed
    // save must not stop the only message that sends it.
    [Fact]
    public async Task Submitting_enqueues_the_document_then_saves_it()
    {
        await _sut.SubmitResultsEnquiryAsync(WindowId, Journey());

        Received.InOrder(() =>
        {
            _queue.EnqueueAsync(QueueOptions.ZendeskQueue,
                Arg.Is<RequestDocument>(d => d.ReferenceNumber == "CYPMD_16to19_RE_4F9C2A1"), Arg.Any<CancellationToken>());
            _requestBlob.SaveRequestAsync(WindowId, Arg.Is<RequestDocument>(d => d.ReferenceNumber == "CYPMD_16to19_RE_4F9C2A1"));
        });
    }

    [Fact]
    public async Task A_failed_document_save_still_leaves_the_message_on_the_queue()
    {
        _requestBlob.SaveRequestAsync(Arg.Any<Guid>(), Arg.Any<RequestDocument>())
            .Returns(Task.FromException(new InvalidOperationException("blob outage")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => _sut.SubmitResultsEnquiryAsync(WindowId, Journey()));

        await _queue.Received(1).EnqueueAsync(QueueOptions.ZendeskQueue, Arg.Any<RequestDocument>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_row_carries_the_student_and_the_submitter()
    {
        await _sut.SubmitResultsEnquiryAsync(WindowId, Journey());

        await _repository.Received(1).UpsertAsync(Arg.Is<ChangeRequestData>(d =>
            d.PupilId == Guid.Parse("33333333-3333-3333-3333-333333333333") &&
            d.PupilFirstname == "Billy" &&
            d.PupilSurname == "B" &&
            d.PupilUpn == "9900000001" &&
            d.OrganisationUrn == 142313L &&
            d.SubmittedById == UserId &&
            d.SubmittedByName == "Ada Editor" &&
            d.SubmittedByEmail == "ada@school.test"));
    }

    [Fact]
    public async Task The_row_describes_the_enquiry_in_words()
    {
        // RequestTypeDescription is what the admin lists show.
        await _sut.SubmitResultsEnquiryAsync(WindowId, Journey());

        await _repository.Received(1).UpsertAsync(Arg.Is<ChangeRequestData>(d =>
            d.RequestTypeDescription == "Results enquiry - Incorrect grade"));
    }

    [Fact]
    public async Task The_timestamp_is_stored_as_the_wall_clock_kind_the_column_accepts()
    {
        // The column is `timestamp without time zone`; Npgsql rejects a Utc kind.
        await _sut.SubmitResultsEnquiryAsync(WindowId, Journey());

        await _repository.Received(1).UpsertAsync(
            Arg.Is<ChangeRequestData>(d => d.Timestamp.Kind == DateTimeKind.Unspecified));
    }

    [Fact]
    public async Task Submitting_saves_the_journey_json_so_the_enquiry_can_be_rebuilt()
    {
        var journey = Journey();

        await _sut.SubmitResultsEnquiryAsync(WindowId, journey);

        await _stateBlob.Received(1).SaveAsync(WindowId, "CYPMD_16to19_RE_4F9C2A1",
            Arg.Is<RequestState>(s =>
                s.SelectedResult!.Qan == "60180882" &&
                s.SelectedResult.Grade == "9" &&
                s.QuestionAnswers["q-revised-grade"].TextValue == "U"));
    }

    [Fact]
    public async Task The_row_is_written_before_the_blob()
    {
        // The row is the record of truth; a blob with no row would be invisible to every admin view.
        await _sut.SubmitResultsEnquiryAsync(WindowId, Journey());

        Received.InOrder(() =>
        {
            _repository.UpsertAsync(Arg.Any<ChangeRequestData>());
            _stateBlob.SaveAsync(WindowId, Arg.Any<string>(), Arg.Any<RequestState>());
        });
    }

    [Fact]
    public async Task Submitting_returns_the_reference_the_confirmation_page_shows()
    {
        var reference = await _sut.SubmitResultsEnquiryAsync(WindowId, Journey());

        Assert.Equal("CYPMD_16to19_RE_4F9C2A1", reference);
    }

    // ── The parked boundary ──────────────────────────────────────────────────

    [Fact]
    public async Task Submitting_dispatches_one_enquiry_message_to_the_zendesk_queue()
    {
        // AB#301974: an enquiry is dispatched to Zendesk at submit time, exactly once, carrying the
        // readable request-type description and the challenged result (QAN / syllabus / session / grade).
        RequestDocument? enqueued = null;
        _queue.EnqueueAsync<RequestDocument>(
                QueueOptions.ZendeskQueue,
                Arg.Do<RequestDocument>(d => enqueued = d),
                Arg.Any<CancellationToken>())
            .Returns(Guid.NewGuid());

        await _sut.SubmitResultsEnquiryAsync(WindowId, Journey());

        await _queue.Received(1).EnqueueAsync<RequestDocument>(
            QueueOptions.ZendeskQueue, Arg.Any<RequestDocument>(), Arg.Any<CancellationToken>());
        Assert.NotNull(enqueued);
        Assert.Equal("CYPMD_16to19_RE_4F9C2A1", enqueued.ReferenceNumber);
        Assert.Equal(ChangeRequestId, enqueued.ChangeRequestId);
        Assert.Equal("Results enquiry - Incorrect grade", enqueued.RequestTypeCode);

        var challenged = Assert.Single(enqueued.Answers, a => a.QuestionId == "challenged-result");
        Assert.Equal("Challenged result", challenged.QuestionTitle);
        Assert.Equal("ResultsEnquiry", challenged.Type);
        Assert.Contains("GCSE (9-1) Art&Des : Fine Art", challenged.Value);
        Assert.Contains("60180882", challenged.Value);
        Assert.Contains("1AD0", challenged.Value);
        Assert.Contains("S2024", challenged.Value);
        Assert.Contains("9", challenged.Value);
    }

    [Fact]
    public async Task Submitting_does_not_send_the_email_itself()
    {
        // The caller sends it, matching SubmitRequestAsync — so the journey controller can decide
        // whether a failure to email should fail the submission (it must not).
        await _sut.SubmitResultsEnquiryAsync(WindowId, Journey());

        await _notifications.DidNotReceiveWithAnyArgs().NotifySubmissionConfirmedAsync(default, default, default!, default!);
    }

    [Fact]
    public async Task Submitting_does_not_run_the_amendment_conflict_check()
    {
        await _sut.SubmitResultsEnquiryAsync(WindowId, Journey());

        await _repository.DidNotReceiveWithAnyArgs()
            .CheckForConflictAsync(default, default, default, default!, default);
    }

    [Fact]
    public async Task The_row_carries_the_subject_of_the_enquiry()
    {
        await _sut.SubmitResultsEnquiryAsync(WindowId, Journey());

        await _repository.Received(1).UpsertAsync(Arg.Is<ChangeRequestData>(d =>
            d.EnquirySubject == EnquirySubject.ForResult(Result())));
    }

    [Fact]
    public async Task A_duplicate_enquiry_is_not_saved_or_queued()
    {
        _repository.UpsertAsync(Arg.Any<ChangeRequestData>())
            .ThrowsAsync(new DuplicateEnquiryException("CYPMD_16to19_RE_AAAAAA1"));

        var refused = await Assert.ThrowsAsync<DuplicateEnquiryException>(
            () => _sut.SubmitResultsEnquiryAsync(WindowId, Journey()));

        Assert.Equal("CYPMD_16to19_RE_AAAAAA1", refused.ExistingReferenceNumber);
        await _stateBlob.DidNotReceiveWithAnyArgs().SaveAsync(default, default!, default!);
        Assert.Empty(_queue.ReceivedCalls());
    }

    [Fact]
    public async Task The_duplicate_lookup_is_for_the_signed_in_school_the_journeys_student_and_not_the_journeys_own_reference()
    {
        var journey = Journey();
        var subject = EnquirySubject.ForResult(Result());
        _repository.FindSubmittedResultsEnquiryReferenceAsync(
                WindowId, 142313, journey.SelectedPupil!.Id, subject, journey.ReferenceNumber, Arg.Any<CancellationToken>())
            .Returns("CYPMD_16to19_RE_AAAAAA1");

        Assert.Equal("CYPMD_16to19_RE_AAAAAA1", await _sut.FindDuplicateResultsEnquiryAsync(WindowId, journey, subject));
    }

    [Fact]
    public async Task The_duplicate_lookup_uses_the_selected_establishments_urn_during_preview()
    {
        _currentUser.OrganisationUrn.Returns(string.Empty);
        _establishmentViewContext.OrganisationUrn.Returns("243546");
        var journey = Journey();
        var subject = EnquirySubject.ForResult(Result());
        _repository.FindSubmittedResultsEnquiryReferenceAsync(
            WindowId, 243546, journey.SelectedPupil!.Id, subject, journey.ReferenceNumber, Arg.Any<CancellationToken>())
            .Returns("CYPMD_16to19_RE_BBBBBB2");

        var duplicate = await _sut.FindDuplicateResultsEnquiryAsync(WindowId, journey, subject);

        Assert.Equal("CYPMD_16to19_RE_BBBBBB2", duplicate);
        await _repository.Received(1).FindSubmittedResultsEnquiryReferenceAsync(
            WindowId, 243546, journey.SelectedPupil.Id, subject, journey.ReferenceNumber, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_duplicate_lookup_returns_nothing_when_neither_establishment_has_a_usable_urn()
    {
        _currentUser.OrganisationUrn.Returns(string.Empty);
        _establishmentViewContext.OrganisationUrn.Returns(string.Empty);
        var journey = Journey();

        var duplicate = await _sut.FindDuplicateResultsEnquiryAsync(
            WindowId, journey, EnquirySubject.ForResult(Result()));

        Assert.Null(duplicate);
        await _repository.DidNotReceiveWithAnyArgs().FindSubmittedResultsEnquiryReferenceAsync(
            default, default, default, default!, default, default);
    }

    [Fact]
    public async Task The_duplicate_lookup_finds_nothing_for_a_journey_with_no_student()
    {
        var journey = Journey();
        journey.SelectedPupil = null;

        Assert.Null(await _sut.FindDuplicateResultsEnquiryAsync(WindowId, journey, EnquirySubject.ForResult(Result())));
        await _repository.DidNotReceiveWithAnyArgs()
            .FindSubmittedResultsEnquiryReferenceAsync(default, default, default, default!, default, default);
    }

    // ── AB#297848: the missing-qualification sibling enquiry ─────────────────

    private static RequestState MissingQualificationJourney() => new()
    {
        SelectedWhatToChange = WhatToChange.MissingQualification,
        CheckingWindow = new CheckingWindowDto
        {
            Title = "16 to 19 2026", KeyStage = KeyStages.Post16,
            CheckingWindowType = CheckingWindowType.Post16,
            StartDate = new DateTime(2026, 10, 1), EndDate = new DateTime(2027, 3, 31)
        },
        ReferenceNumber = "CYPMD_16to19_RE_1A2B3C4",
        SelectedPupilId = Guid.NewGuid().ToString(),
        SelectedPupil = new PupilDto
        {
            Id = Guid.Parse("33333333-3333-3333-3333-333333333333"),
            Firstname = "Billy", Surname = "B", Sex = "M", DateOfBirth = "12/03/2007",
            Age = 19, Cypmd_Id = "500001", Identifier = "9900000001"
        },
        SelectedQualification = new QualificationReference
        {
            Qan = "60146084", QualificationTitle = "AQA Level 1/Level 2 GCSE (9-1) in Mathematics",
            AwardingOrganisation = "AQA", Grades = ["1", "2", "3"],
            SyllabusCodes =
            [
                new SyllabusCode { Code = "8300F", Title = "Mathematics Foundation Tier" },
                new SyllabusCode { Code = "8300H", Title = "Mathematics Higher Tier" }
            ]
        },
        QuestionAnswers = new Dictionary<string, QuestionAnswer>
        {
            ["q-syllabus-code"] = new() { TextValue = "8300H" },
            ["q-missing-grade"] = new() { TextValue = "2" }
        },
        QuestionHistory = ["select-qualification", "qualification-details", "additional-info"]
    };

    /// <summary>
    /// The page that holds the syllabus question. The service finds the answer by question type,
    /// so the page and question ids here are test data only.
    /// </summary>
    private void UseMissingQualificationFlow() =>
        _flowService.GetConfigAsync(WhatToChange.MissingQualification, Arg.Any<CheckingWindowType>())
            .Returns(new QuestionFlowConfig
            {
                FirstPageId = "select-qualification",
                Pages =
                [
                    new JourneyPage
                    {
                        Id = "qualification-details",
                        Questions =
                        [
                            new Question { Id = "q-syllabus-code", Type = QuestionType.SyllabusSelect, Title = "Select syllabus code", Role = QuestionRole.EnquirySyllabusCode },
                            new Question { Id = "q-missing-grade", Type = QuestionType.GradeSelect, Title = "Select grade" }
                        ]
                    }
                ]
            });

    // ── #863: roles and meanings on the answers ──────────────────────────────

    [Theory]
    [InlineData(true, OptionMeaning.Yes)]
    [InlineData(false, OptionMeaning.No)]
    public async Task Each_answer_carries_its_question_role_and_the_chosen_option_meaning(
        bool cohortWide, OptionMeaning expected)
    {
        _flowService.GetConfigAsync(WhatToChange.IncorrectGrade, Arg.Any<CheckingWindowType>())
            .Returns(new QuestionFlowConfig
            {
                FirstPageId = "cohort-scope",
                Pages =
                [
                    new JourneyPage
                    {
                        Id = "cohort-scope",
                        Questions =
                        [
                            new Question
                            {
                                Id = "q-cohort-scope", Type = QuestionType.Radio, Title = "Whole cohort?",
                                Role = QuestionRole.EnquiryCohortScope,
                                Options =
                                [
                                    new QuestionOption { Value = "yes", Label = "Yes", Meaning = OptionMeaning.Yes },
                                    new QuestionOption { Value = "no", Label = "No", Meaning = OptionMeaning.No }
                                ]
                            }
                        ]
                    },
                    new JourneyPage
                    {
                        Id = "grade-details",
                        Questions =
                        [
                            new Question { Id = "q-revised-grade", Type = QuestionType.GradeSelect, Title = "Grade", Role = QuestionRole.EnquiryGrade }
                        ]
                    },
                    new JourneyPage
                    {
                        Id = "additional-info",
                        Questions = [new Question { Id = "q-additional-info", Type = QuestionType.TextArea, Title = "Anything else?" }]
                    }
                ]
            });

        var answers = (await SubmitAndCapture(Journey(cohortWide))).Answers;

        var scope = Assert.Single(answers, a => a.Role == QuestionRole.EnquiryCohortScope);
        Assert.Equal(expected, scope.Meaning);
        var grade = Assert.Single(answers, a => a.Role == QuestionRole.EnquiryGrade);
        Assert.Equal("U", grade.RawValue);
        Assert.Null(grade.Meaning);
        // A question with no role gives an answer with no role.
        Assert.Null(Assert.Single(answers, a => a.QuestionId == "q-additional-info").Role);
    }

    [Fact]
    public void A_role_and_a_meaning_are_written_to_the_queue_message_by_name()
    {
        // The worker reads the message. A name stays the same when the enum order changes.
        var json = System.Text.Json.JsonSerializer.Serialize(new AnswerRecord
        {
            QuestionId = "q", QuestionTitle = "t", Type = "Radio",
            Role = QuestionRole.EnquiryCohortScope, Meaning = OptionMeaning.Yes
        });

        Assert.Contains("\"Role\":\"Enquiry.CohortScope\"", json);
        Assert.Contains("\"Meaning\":\"Yes\"", json);
        var back = System.Text.Json.JsonSerializer.Deserialize<AnswerRecord>(json)!;
        Assert.Equal(QuestionRole.EnquiryCohortScope, back.Role);
    }

    /// <summary>Submits the journey and returns the one message put on the Zendesk queue.</summary>
    private async Task<RequestDocument> SubmitAndCapture(RequestState journey)
    {
        RequestDocument? enqueued = null;
        _queue.EnqueueAsync<RequestDocument>(
                QueueOptions.ZendeskQueue,
                Arg.Do<RequestDocument>(d => enqueued = d),
                Arg.Any<CancellationToken>())
            .Returns(Guid.NewGuid());

        await _sut.SubmitResultsEnquiryAsync(WindowId, journey);

        Assert.NotNull(enqueued);
        return enqueued;
    }

    /// <summary>Issue #577: a QAN with no syllabus codes, whose syllabus question is therefore hidden.</summary>
    private static RequestState MissingQualificationJourneyWithoutSyllabusCodes()
    {
        var journey = MissingQualificationJourney();
        journey.SelectedQualification = new QualificationReference
        {
            Qan = "60146084",
            QualificationTitle = "AQA Level 1/Level 2 GCSE (9-1) in Mathematics",
            AwardingOrganisation = "AQA",
            Grades = ["1", "2", "3"]
        };
        journey.QuestionAnswers.Remove("q-syllabus-code");
        return journey;
    }

    [Fact]
    public async Task A_missing_qualification_enquiry_persists_with_its_own_amendment_type_and_description()
    {
        await _sut.SubmitResultsEnquiryAsync(WindowId, MissingQualificationJourney());

        await _repository.Received(1).UpsertAsync(Arg.Is<ChangeRequestData>(d =>
            d.AmendmentType == WhatToChange.MissingQualification &&
            d.RequestTypeDescription == "Results enquiry - Missing qualification" &&
            d.Status == RequestStatus.Submitted &&
            d.RequestType == RequestType.ResultsEnquiry));
    }

    [Fact]
    public async Task A_missing_qualification_row_has_a_subject_with_no_session()
    {
        await _sut.SubmitResultsEnquiryAsync(WindowId, MissingQualificationJourney());

        await _repository.Received(1).UpsertAsync(Arg.Is<ChangeRequestData>(d =>
            d.EnquirySubject!.Session == null && d.EnquirySubject.Qan == "60146084"));
    }

    [Fact]
    public async Task A_missing_qualification_enquiry_dispatches_one_message()
    {
        UseMissingQualificationFlow();
        RequestDocument? enqueued = null;
        _queue.EnqueueAsync<RequestDocument>(
                QueueOptions.ZendeskQueue,
                Arg.Do<RequestDocument>(d => enqueued = d),
                Arg.Any<CancellationToken>())
            .Returns(Guid.NewGuid());

        await _sut.SubmitResultsEnquiryAsync(WindowId, MissingQualificationJourney());

        await _queue.Received(1).EnqueueAsync<RequestDocument>(
            QueueOptions.ZendeskQueue, Arg.Any<RequestDocument>(), Arg.Any<CancellationToken>());
        Assert.NotNull(enqueued);
        Assert.Equal("Results enquiry - Missing qualification", enqueued.RequestTypeCode);
        Assert.Equal(ChangeRequestId, enqueued.ChangeRequestId);

        var challenged = Assert.Single(enqueued.Answers, a => a.QuestionId == "challenged-qualification");
        Assert.Equal("Challenged qualification", challenged.QuestionTitle);
        Assert.Equal("ResultsEnquiry", challenged.Type);
        Assert.Contains("AQA Level 1/Level 2 GCSE (9-1) in Mathematics", challenged.Value);
        Assert.Contains("60146084", challenged.Value);
        Assert.Contains("AQA", challenged.Value);
        Assert.Contains("8300H", challenged.Value);
    }

    [Fact]
    public async Task A_missing_qualification_enquiry_without_syllabus_codes_omits_the_syllabus_segment()
    {
        RequestDocument? enqueued = null;
        _queue.EnqueueAsync<RequestDocument>(
                QueueOptions.ZendeskQueue,
                Arg.Do<RequestDocument>(d => enqueued = d),
                Arg.Any<CancellationToken>())
            .Returns(Guid.NewGuid());

        await _sut.SubmitResultsEnquiryAsync(WindowId, MissingQualificationJourneyWithoutSyllabusCodes());

        Assert.NotNull(enqueued);
        var challenged = Assert.Single(enqueued.Answers, a => a.QuestionId == "challenged-qualification");
        Assert.Contains("AQA Level 1/Level 2 GCSE (9-1) in Mathematics", challenged.Value);
        Assert.Contains("60146084", challenged.Value);
        Assert.DoesNotContain("syllabus", challenged.Value);
    }

    [Fact]
    public async Task Submission_requires_a_selected_qualification()
    {
        var journey = MissingQualificationJourney();
        journey.SelectedQualification = null;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _sut.SubmitResultsEnquiryAsync(WindowId, journey));
        await _repository.DidNotReceiveWithAnyArgs().UpsertAsync(default!);
    }

    [Fact]
    public async Task A_missing_qualification_enquiry_does_not_require_a_selected_result()
    {
        // SelectedResult is the incorrect-grade path's subject; a missing qualification has none.
        var journey = MissingQualificationJourney();
        Assert.Null(journey.SelectedResult);

        var reference = await _sut.SubmitResultsEnquiryAsync(WindowId, journey);

        Assert.Equal("CYPMD_16to19_RE_1A2B3C4", reference);
    }

    [Fact]
    public async Task An_amendment_still_cannot_route_through_the_enquiry_path()
    {
        var journey = MissingQualificationJourney();
        journey.SelectedWhatToChange = WhatToChange.Remove;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _sut.SubmitResultsEnquiryAsync(WindowId, journey));
    }

    // ── AB#298704: the result-does-not-belong sibling enquiry ────────────────

    private static RequestState ResultDoesNotBelongJourney() => new()
    {
        SelectedWhatToChange = WhatToChange.ResultDoesNotBelong,
        CheckingWindow = new CheckingWindowDto
        {
            Title = "16 to 19 2026", KeyStage = KeyStages.Post16,
            CheckingWindowType = CheckingWindowType.Post16,
            StartDate = new DateTime(2026, 10, 1), EndDate = new DateTime(2027, 3, 31)
        },
        ReferenceNumber = "CYPMD_16to19_RE_9D8E7F6",
        SelectedPupilId = Guid.NewGuid().ToString(),
        SelectedPupil = new PupilDto
        {
            Id = Guid.Parse("33333333-3333-3333-3333-333333333333"),
            Firstname = "Billy", Surname = "B", Sex = "M", DateOfBirth = "12/03/2007",
            Age = 19, Cypmd_Id = "1596410810", Identifier = "9900000001"
        },
        SelectedResult = Result(),
        QuestionAnswers = new Dictionary<string, QuestionAnswer>
        {
            ["q-additional-info"] = new() { TextValue = "QAN 60322222 grade B also does not belong" }
        },
        QuestionHistory = ["select-student", "select-result", "additional-info"]
    };

    [Fact]
    public async Task Submitting_a_result_does_not_belong_enquiry_persists_the_row_with_its_own_description()
    {
        // AB#298704: third enquiry kind. Subject is the selected result (like incorrect grade,
        // unlike missing qualification), and the description is the support-facing label.
        var journey = ResultDoesNotBelongJourney();

        await _sut.SubmitResultsEnquiryAsync(WindowId, journey);

        await _repository.Received(1).UpsertAsync(Arg.Is<ChangeRequestData>(d =>
            d.RequestType == RequestType.ResultsEnquiry &&
            d.RequestTypeDescription == "Results enquiry - Result does not belong to student" &&
            d.AmendmentType == WhatToChange.ResultDoesNotBelong &&
            d.Status == RequestStatus.Submitted));
    }

    [Fact]
    public async Task A_ks4_autumn_result_does_not_belong_enquiry_is_described_with_pupil()
    {
        var journey = ResultDoesNotBelongJourney();
        journey.CheckingWindow = new CheckingWindowDto
        {
            Title = "KS4 Autumn 2026", KeyStage = KeyStages.KS4,
            CheckingWindowType = CheckingWindowType.KS4Autumn,
            StartDate = new DateTime(2026, 10, 1), EndDate = new DateTime(2027, 3, 31)
        };

        await _sut.SubmitResultsEnquiryAsync(WindowId, journey);

        await _repository.Received(1).UpsertAsync(Arg.Is<ChangeRequestData>(d =>
            d.RequestTypeDescription == "Results enquiry - Result does not belong to pupil"));
    }

    [Fact]
    public async Task A_result_does_not_belong_enquiry_without_a_selected_result_is_rejected()
    {
        var journey = ResultDoesNotBelongJourney();
        journey.SelectedResult = null;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _sut.SubmitResultsEnquiryAsync(WindowId, journey));
    }

    [Fact]
    public async Task A_result_does_not_belong_enquiry_dispatches_one_message()
    {
        RequestDocument? enqueued = null;
        _queue.EnqueueAsync<RequestDocument>(
                QueueOptions.ZendeskQueue,
                Arg.Do<RequestDocument>(d => enqueued = d),
                Arg.Any<CancellationToken>())
            .Returns(Guid.NewGuid());

        await _sut.SubmitResultsEnquiryAsync(WindowId, ResultDoesNotBelongJourney());

        await _queue.Received(1).EnqueueAsync<RequestDocument>(
            QueueOptions.ZendeskQueue, Arg.Any<RequestDocument>(), Arg.Any<CancellationToken>());
        Assert.NotNull(enqueued);
        Assert.Equal("CYPMD_16to19_RE_9D8E7F6", enqueued.ReferenceNumber);
        Assert.Equal("Results enquiry - Result does not belong to student", enqueued.RequestTypeCode);

        var challenged = Assert.Single(enqueued.Answers, a => a.QuestionId == "challenged-result");
        Assert.Contains("60180882", challenged.Value);
        Assert.Contains("1AD0", challenged.Value);
    }

    // ── #861: the structured enquiry part ───────────────────────────────────

    [Fact]
    public async Task An_incorrect_grade_message_carries_the_result_as_separate_values()
    {
        var journey = Journey();
        journey.SelectedResultQualification = new QualificationReference
        {
            Qan = "60180882", QualificationTitle = "Pearson Edexcel GCSE (9-1) in Art and Design", AwardingOrganisation = "Pearson"
        };

        var enquiry = (await SubmitAndCapture(journey)).Enquiry;

        Assert.NotNull(enquiry);
        Assert.Equal(WhatToChange.IncorrectGrade, enquiry.Type);
        Assert.Equal("60180882", enquiry.Qan);
        Assert.Equal("Pearson Edexcel GCSE (9-1) in Art and Design", enquiry.QualificationName);
        Assert.Equal("1AD0", enquiry.SyllabusCode);
        Assert.Equal("9", enquiry.CurrentGrade);
        Assert.Equal("Pearson", enquiry.AwardingOrganisation);
        Assert.Empty(Warnings());
    }

    [Fact]
    public async Task A_result_whose_qan_is_not_in_the_reference_sends_the_results_file_name()
    {
        // The results files and the qualification reference come from different teams, so a
        // result can have no reference entry.
        var journey = Journey();
        journey.SelectedResultQualification = null;

        var enquiry = (await SubmitAndCapture(journey)).Enquiry;

        Assert.NotNull(enquiry);
        Assert.Equal("GCSE (9-1) Art&Des : Fine Art", enquiry.QualificationName);
        Assert.Equal("60180882", enquiry.Qan);
        Assert.Equal(string.Empty, enquiry.AwardingOrganisation);
        // The ticket is still queued, and the warning names the reference number.
        await _queue.Received(1).EnqueueAsync<RequestDocument>(
            QueueOptions.ZendeskQueue, Arg.Any<RequestDocument>(), Arg.Any<CancellationToken>());
        var warning = Assert.Single(Warnings());
        Assert.Contains("CYPMD_16to19_RE_4F9C2A1", warning);
    }

    [Fact]
    public async Task A_result_does_not_belong_message_carries_the_result_as_separate_values()
    {
        var journey = ResultDoesNotBelongJourney();
        journey.SelectedResultQualification = new QualificationReference
        {
            Qan = "60180882", QualificationTitle = "Pearson Edexcel GCSE (9-1) in Art and Design", AwardingOrganisation = "Pearson"
        };

        var enquiry = (await SubmitAndCapture(journey)).Enquiry;

        Assert.NotNull(enquiry);
        Assert.Equal(WhatToChange.ResultDoesNotBelong, enquiry.Type);
        Assert.Equal("60180882", enquiry.Qan);
        Assert.Equal("Pearson Edexcel GCSE (9-1) in Art and Design", enquiry.QualificationName);
        Assert.Equal("Pearson", enquiry.AwardingOrganisation);
        Assert.Equal("1AD0", enquiry.SyllabusCode);
        Assert.Equal("9", enquiry.CurrentGrade);
    }

    [Fact]
    public async Task A_result_does_not_belong_message_for_a_qan_not_in_the_reference_has_no_ao_name()
    {
        var journey = ResultDoesNotBelongJourney();
        journey.SelectedResultQualification = null;

        var enquiry = (await SubmitAndCapture(journey)).Enquiry;

        Assert.NotNull(enquiry);
        Assert.Equal(string.Empty, enquiry.AwardingOrganisation);
        var warning = Assert.Single(Warnings());
        Assert.Contains("CYPMD_16to19_RE_9D8E7F6", warning);
    }

    // The rendered text of each warning that the service logged.
    private List<string> Warnings() => _logger.ReceivedCalls()
        .Where(c => c.GetMethodInfo().Name == nameof(ILogger.Log)
            && c.GetArguments()[0] is LogLevel.Warning)
        .Select(c => c.GetArguments()[2]?.ToString() ?? string.Empty)
        .ToList();

    [Fact]
    public async Task A_missing_qualification_message_carries_the_qualification_and_the_selected_syllabus_code()
    {
        UseMissingQualificationFlow();

        var document = await SubmitAndCapture(MissingQualificationJourney());

        var enquiry = document.Enquiry;
        Assert.NotNull(enquiry);
        Assert.Equal(WhatToChange.MissingQualification, enquiry.Type);
        // #859: the ticket sends the school user's email address.
        Assert.Equal("ada@school.test", document.SubmittedBy.Email);
        Assert.Equal("60146084", enquiry.Qan);
        Assert.Equal("AQA Level 1/Level 2 GCSE (9-1) in Mathematics", enquiry.QualificationName);
        Assert.Equal("AQA", enquiry.AwardingOrganisation);
        // The school's answer, not the qualification's first syllabus code.
        Assert.Equal("8300H", enquiry.SyllabusCode);
        Assert.Equal(string.Empty, enquiry.CurrentGrade);
        var challenged = Assert.Single(document.Answers, a => a.QuestionId == "challenged-qualification");
        Assert.Contains("syllabus 8300H", challenged.Value);
    }

    [Fact]
    public async Task A_missing_qualification_without_syllabus_codes_sends_no_syllabus_code()
    {
        UseMissingQualificationFlow();

        var enquiry = (await SubmitAndCapture(MissingQualificationJourneyWithoutSyllabusCodes())).Enquiry;

        Assert.NotNull(enquiry);
        Assert.Equal(string.Empty, enquiry.SyllabusCode);
    }

    [Fact]
    public async Task A_syllabus_answer_that_is_not_one_of_the_qualifications_codes_is_not_sent()
    {
        UseMissingQualificationFlow();
        var journey = MissingQualificationJourney();
        journey.QuestionAnswers["q-syllabus-code"] = new() { TextValue = "9999X" };

        var enquiry = (await SubmitAndCapture(journey)).Enquiry;

        Assert.NotNull(enquiry);
        Assert.Equal(string.Empty, enquiry.SyllabusCode);
    }

    // ── Guard rails ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData("window")]
    [InlineData("pupil")]
    [InlineData("result")]
    [InlineData("reference")]
    public async Task An_incomplete_journey_is_refused_rather_than_half_written(string missing)
    {
        var journey = Journey();
        switch (missing)
        {
            case "window": journey.CheckingWindow = null; break;
            case "pupil": journey.SelectedPupil = null; break;
            case "result": journey.SelectedResult = null; break;
            case "reference": journey.ReferenceNumber = null; break;
        }

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _sut.SubmitResultsEnquiryAsync(WindowId, journey));
        await _repository.DidNotReceiveWithAnyArgs().UpsertAsync(default!);
        await _stateBlob.DidNotReceiveWithAnyArgs().SaveAsync(default, default!, default!);
    }

    [Fact]
    public async Task A_journey_for_a_different_change_type_is_refused()
    {
        // This method is the enquiry path only; routing an amendment through it would store the wrong
        // RequestType and silently bypass the rules engine.
        var journey = Journey();
        journey.SelectedWhatToChange = WhatToChange.Remove;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _sut.SubmitResultsEnquiryAsync(WindowId, journey));
    }

    [Fact]
    public async Task The_single_pupil_branch_submits_without_a_cohort_count()
    {
        await _sut.SubmitResultsEnquiryAsync(WindowId, Journey(cohortWide: false));

        await _repository.Received(1).UpsertAsync(Arg.Any<ChangeRequestData>());
        await _stateBlob.Received(1).SaveAsync(WindowId, Arg.Any<string>(), Arg.Any<RequestState>());
    }

    [Fact]
    public async Task Comments_are_optional()
    {
        await _sut.SubmitResultsEnquiryAsync(WindowId, Journey(additionalInfo: null));

        await _stateBlob.Received(1).SaveAsync(WindowId, Arg.Any<string>(), Arg.Any<RequestState>());
    }
}
