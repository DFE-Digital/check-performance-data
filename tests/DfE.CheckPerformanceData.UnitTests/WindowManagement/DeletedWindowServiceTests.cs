using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Application.RequestSubmission;
using DfE.CheckPerformanceData.Application.WindowManagement;
using DfE.CheckPerformanceData.Domain.Enums;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.WindowManagement;

public class DeletedWindowServiceTests
{
    private static readonly Guid WindowId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly DeletedWindowDto Deleted = new(WindowId, "KS4 June 2026", DateTime.UtcNow, "admin@example.com");

    private readonly IDeletedWindowRepository _repository = Substitute.For<IDeletedWindowRepository>();
    private readonly IRequestBlobClient _requestBlobClient = Substitute.For<IRequestBlobClient>();
    private readonly IQueueService _queue = Substitute.For<IQueueService>();
    private readonly IWindowBlobStorage _blobStorage = Substitute.For<IWindowBlobStorage>();
    private readonly IWindowRepository _windows = Substitute.For<IWindowRepository>();
    private readonly ICheckingExerciseService _checkingExercises = Substitute.For<ICheckingExerciseService>();

    private DeletedWindowService Build() =>
        new(_repository, _requestBlobClient, _queue, _blobStorage, _windows, _checkingExercises);

    private static readonly CheckingExerciseDto Exercise = new()
    {
        ExerciseType = CheckingExerciseType.PupilData,
        StartDate = new DateTime(2026, 6, 1),
        EndDate = new DateTime(2026, 6, 30)
    };

    private void GivenTheRestoredWindowHasAnExerciseThat(bool hasEnded)
    {
        _windows.GetByIdAsync(WindowId, Arg.Any<CancellationToken>()).Returns(new CheckingWindowDto
        {
            Id = WindowId,
            Title = Deleted.Title,
            KeyStage = KeyStages.KS4,
            CheckingWindowType = CheckingWindowType.KS4June,
            StartDate = Exercise.StartDate,
            EndDate = Exercise.EndDate,
            Exercises = [Exercise]
        });
        _checkingExercises.HasClosed(Exercise).Returns(hasEnded);
    }

    private static RequestDocument Document(string reference) => new()
    {
        ChangeRequestId = Guid.NewGuid(),
        ReferenceNumber = reference,
        SubmittedBy = new UserDetails { UserId = "u1", DisplayName = "Test User" },
        CheckingWindowType = "KS4June",
        RequestTypeCode = "Remove",
        School = new SchoolDetails { Urn = "100000", Name = "Test School" },
        Pupil = new PupilDetails
        {
            Id = "p1", CypmdId = "c1", Firstname = "Test", Surname = "Pupil",
            DateOfBirth = "01/01/2010", Sex = "M", Age = 15, Upn = "UPN1"
        },
        Answers = []
    };

    // The repository runs the work it is given, as its transaction would.
    private void GivenTheDeletedWindow(params RequestToResend[] toResend)
    {
        _repository.FindAsync(WindowId, Arg.Any<CancellationToken>()).Returns(Deleted);
        _repository.GetRequestsToResendAsync(WindowId, Arg.Any<CancellationToken>()).Returns(toResend);
        _repository.RestoreAsync(WindowId, Arg.Any<Func<Task>>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                await call.Arg<Func<Task>>()();
                return Deleted.Title;
            });
        foreach (var request in toResend)
            _requestBlobClient.GetRequestAsync(WindowId, request.ReferenceNumber).Returns(Document(request.ReferenceNumber));
    }

    [Fact]
    public async Task List_returns_the_repository_rows()
    {
        _repository.ListAsync(Arg.Any<CancellationToken>()).Returns([Deleted]);

        Assert.Equal(Deleted, Assert.Single(await Build().ListAsync(CancellationToken.None)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IsDeleted_returns_the_repository_answer(bool deleted)
    {
        _repository.IsDeletedAsync(WindowId, Arg.Any<CancellationToken>()).Returns(deleted);

        Assert.Equal(deleted, await Build().IsDeletedAsync(WindowId, CancellationToken.None));
    }

    [Fact]
    public async Task Restore_returns_the_restored_title()
    {
        GivenTheDeletedWindow();

        Assert.Equal(new RestoredWindow("KS4 June 2026", HasEndedExercise: false),
            await Build().RestoreAsync(WindowId, CancellationToken.None));
        await _queue.DidNotReceiveWithAnyArgs().EnqueueAsync<RequestDocument>(default!, default!, default);
    }

    [Fact]
    public async Task Restore_of_a_window_that_is_not_deleted_returns_null_and_changes_nothing()
    {
        _repository.FindAsync(WindowId, Arg.Any<CancellationToken>()).Returns((DeletedWindowDto?)null);

        Assert.Null(await Build().RestoreAsync(WindowId, CancellationToken.None));
        await _repository.DidNotReceiveWithAnyArgs().RestoreAsync(default, default!, default);
    }

    [Fact]
    public async Task Restore_puts_each_stuck_request_on_its_queue_again()
    {
        GivenTheDeletedWindow(
            new RequestToResend("REF-UNDECIDED", ResendQueue.RulesEngine),
            new RequestToResend("REF-QUEUED", ResendQueue.Zendesk));

        await Build().RestoreAsync(WindowId, CancellationToken.None);

        await _queue.Received(1).EnqueueAsync(
            QueueOptions.RulesEngineQueue,
            Arg.Is<RequestDocument>(d => d.ReferenceNumber == "REF-UNDECIDED"),
            Arg.Any<CancellationToken>());
        await _queue.Received(1).EnqueueAsync(
            QueueOptions.ZendeskQueue,
            Arg.Is<RequestDocument>(d => d.ReferenceNumber == "REF-QUEUED"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Restore_with_a_missing_request_document_throws_and_restores_nothing()
    {
        GivenTheDeletedWindow(new RequestToResend("REF-QUEUED", ResendQueue.Zendesk));
        _requestBlobClient.GetRequestAsync(WindowId, "REF-QUEUED").Returns((RequestDocument?)null);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Build().RestoreAsync(WindowId, CancellationToken.None));

        await _repository.DidNotReceiveWithAnyArgs().RestoreAsync(default, default!, default);
        await _queue.DidNotReceiveWithAnyArgs().EnqueueAsync<RequestDocument>(default!, default!, default);
    }

    [Fact]
    public async Task Restore_that_finds_the_window_already_restored_sends_nothing()
    {
        // A second admin restored the window between the read and the transaction.
        GivenTheDeletedWindow(new RequestToResend("REF-QUEUED", ResendQueue.Zendesk));
        _repository.RestoreAsync(WindowId, Arg.Any<Func<Task>>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);

        Assert.Null(await Build().RestoreAsync(WindowId, CancellationToken.None));
        await _queue.DidNotReceiveWithAnyArgs().EnqueueAsync<RequestDocument>(default!, default!, default);
    }

    [Fact]
    public async Task Purge_deletes_the_rows_then_the_blob_container()
    {
        _repository.PurgeAsync(WindowId, Arg.Any<CancellationToken>()).Returns(true);

        Assert.True(await Build().PurgeAsync(WindowId, CancellationToken.None));

        Received.InOrder(() =>
        {
            _repository.PurgeAsync(WindowId, Arg.Any<CancellationToken>());
            _blobStorage.DeleteWindowContainerAsync(WindowId, Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task Purge_of_a_window_that_is_not_deleted_keeps_its_blobs()
    {
        _repository.PurgeAsync(WindowId, Arg.Any<CancellationToken>()).Returns(false);

        Assert.False(await Build().PurgeAsync(WindowId, CancellationToken.None));
        await _blobStorage.DidNotReceiveWithAnyArgs().DeleteWindowContainerAsync(default, default);
    }

    // The automatic hand-over skips a deleted window, so the admin is told to check.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Restore_says_whether_an_exercise_has_ended(bool hasEnded)
    {
        GivenTheDeletedWindow();
        GivenTheRestoredWindowHasAnExerciseThat(hasEnded);

        var restored = await Build().RestoreAsync(WindowId, CancellationToken.None);

        Assert.Equal(hasEnded, restored!.HasEndedExercise);
    }
}
