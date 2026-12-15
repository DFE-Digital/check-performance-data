using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.WindowManagement;
using DfE.CheckPerformanceData.Domain.Enums;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.WindowManagement;

public class DeleteWindowServiceTests
{
    private static readonly Guid WindowId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private readonly IWindowDeletionRepository _repository = Substitute.For<IWindowDeletionRepository>();
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 9, 30, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider _time = new(Now);

    private sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private DeleteWindowService Build() => new(_repository, _currentUser, _time);

    [Fact]
    public async Task Preview_groups_every_request_status_into_what_the_admin_loses()
    {
        _repository.CountRequestsByStatusAsync(WindowId, Arg.Any<CancellationToken>())
            .Returns(new Dictionary<RequestStatus, int>
            {
                [RequestStatus.InProgress] = 1,
                [RequestStatus.ReadyToSubmit] = 2,
                [RequestStatus.Submitted] = 7,
                [RequestStatus.Withdrawn] = 5,
                [RequestStatus.NotSubmitted] = 6
            });
        // Four of the seven submitted requests are already on their way to Zendesk (#536).
        _repository.CountSentForProcessingAsync(WindowId, Arg.Any<CancellationToken>()).Returns(4);
        _repository.CountEgressRunsAsync(WindowId, Arg.Any<CancellationToken>()).Returns(7);

        var preview = await Build().PreviewAsync(WindowId, CancellationToken.None);

        Assert.Equal(3, preview.Drafts);
        Assert.Equal(3, preview.SubmittedNotSent);
        Assert.Equal(4, preview.SentForProcessing);
        Assert.Equal(11, preview.WithdrawnOrCancelled);
        Assert.Equal(7, preview.EgressRuns);
        Assert.Equal(21, preview.TotalRequests);
    }

    public static TheoryData<RequestStatus> AllStatuses() => new(Enum.GetValues<RequestStatus>());

    // A new status that no bucket names would be deleted without the page counting it.
    [Theory]
    [MemberData(nameof(AllStatuses))]
    public async Task Every_request_status_is_counted(RequestStatus status)
    {
        _repository.CountRequestsByStatusAsync(WindowId, Arg.Any<CancellationToken>())
            .Returns(new Dictionary<RequestStatus, int> { [status] = 1 });

        var preview = await Build().PreviewAsync(WindowId, CancellationToken.None);

        Assert.Equal(1, preview.TotalRequests);
    }

    [Fact]
    public async Task Preview_of_a_window_with_no_requests_has_none()
    {
        _repository.CountRequestsByStatusAsync(WindowId, Arg.Any<CancellationToken>())
            .Returns(new Dictionary<RequestStatus, int>());

        var preview = await Build().PreviewAsync(WindowId, CancellationToken.None);

        Assert.False(preview.HasRequests);
    }

    private void GivenTheAdmin(string email, string userId = "user-id-123")
    {
        _currentUser.Email.Returns(email);
        _currentUser.UserId.Returns(userId);
        _repository.SoftDeleteAsync(WindowId, Arg.Any<DateTime>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(true);
    }

    [Fact]
    public async Task Delete_marks_the_window_deleted_now_by_the_admin_email()
    {
        GivenTheAdmin("admin@example.com");

        Assert.Equal(DeleteWindowResult.Deleted, await Build().DeleteAsync(WindowId, CancellationToken.None));

        await _repository.Received(1).SoftDeleteAsync(
            WindowId,
            Arg.Is<DateTime>(d => d == Now.UtcDateTime && d.Kind == DateTimeKind.Utc),
            "admin@example.com",
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Delete_by_an_admin_with_no_email_records_the_user_id(string email)
    {
        GivenTheAdmin(email, userId: "user-id-123");

        Assert.Equal(DeleteWindowResult.Deleted, await Build().DeleteAsync(WindowId, CancellationToken.None));

        await _repository.Received(1).SoftDeleteAsync(
            WindowId, Arg.Any<DateTime>(), "user-id-123", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Delete_of_an_unknown_window_returns_false()
    {
        GivenTheAdmin("admin@example.com");
        _repository.SoftDeleteAsync(WindowId, Arg.Any<DateTime>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(false);

        Assert.Equal(DeleteWindowResult.NotFound, await Build().DeleteAsync(WindowId, CancellationToken.None));
    }

    [Fact]
    public async Task Delete_by_a_user_with_no_email_and_no_user_id_deletes_nothing()
    {
        GivenTheAdmin("", userId: "");

        await Assert.ThrowsAsync<ArgumentException>(
            () => Build().DeleteAsync(WindowId, CancellationToken.None));

        await _repository.DidNotReceiveWithAnyArgs().SoftDeleteAsync(default, default, default!, default);
    }

    [Fact]
    public async Task Delete_while_an_egress_run_is_in_progress_deletes_nothing()
    {
        GivenTheAdmin("admin@example.com");
        _repository.CountEgressRunsInProgressAsync(WindowId, Arg.Any<CancellationToken>()).Returns(1);

        Assert.Equal(DeleteWindowResult.EgressRunInProgress, await Build().DeleteAsync(WindowId, CancellationToken.None));

        await _repository.DidNotReceiveWithAnyArgs().SoftDeleteAsync(default, default, default!, default);
    }

    [Fact]
    public async Task Preview_counts_the_egress_runs_in_progress()
    {
        _repository.CountRequestsByStatusAsync(WindowId, Arg.Any<CancellationToken>())
            .Returns(new Dictionary<RequestStatus, int>());
        _repository.CountEgressRunsInProgressAsync(WindowId, Arg.Any<CancellationToken>()).Returns(2);

        var preview = await Build().PreviewAsync(WindowId, CancellationToken.None);

        Assert.Equal(2, preview.EgressRunsInProgress);
        Assert.False(preview.CanDelete);
    }
}
