using DfE.CheckPerformanceData.E2ETests.Helpers;

namespace DfE.CheckPerformanceData.Application.UnitTests.E2ESource;

// The email journey skips only for its environment: no development capture, or a stack that
// declares it starts no worker. Anything else runs, so a broken worker fails the test.
public sealed class EmailJourneyPreconditionsTests
{
    [Fact]
    public void NoCapture_Skips_AndSaysWhy()
    {
        var reason = EmailJourneyPreconditions.SkipReason(captureStatus: 404, workerAnswered: true);

        Assert.NotNull(reason);
        Assert.Contains("/dev/notify/emails", reason);
    }

    [Fact]
    public void ADeclaredAbsentWorker_Skips_AndSaysWhy()
    {
        var reason = EmailJourneyPreconditions.SkipReason(captureStatus: 200, workerAnswered: null, workerDeclaredAbsent: true);

        Assert.NotNull(reason);
        Assert.Contains("worker", reason);
        Assert.Contains("none", reason);
    }

    // An address that is set but silent is a dead worker. It must fail, never read as a skip.
    [Fact]
    public void AWorkerAddressThatDoesNotAnswer_IsAFailure_NotASkip()
    {
        Assert.Null(EmailJourneyPreconditions.SkipReason(captureStatus: 200, workerAnswered: false));

        var failure = EmailJourneyPreconditions.FailureReason(workerAnswered: false);

        Assert.NotNull(failure);
        Assert.Contains("worker", failure);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void AnAnsweringOrUnaskedWorker_IsNotAFailure(bool? workerAnswered)
    {
        Assert.Null(EmailJourneyPreconditions.FailureReason(workerAnswered));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void CaptureAndAWorker_OrNoWayToAskForTheWorker_Runs(bool? workerAnswered)
    {
        Assert.Null(EmailJourneyPreconditions.SkipReason(captureStatus: 200, workerAnswered));
    }

    // Any other answer is a fault of the stack, not of the environment. The test runs and fails.
    [Theory]
    [InlineData(403)]
    [InlineData(500)]
    [InlineData(302)]
    public void AnyOtherCaptureAnswer_Runs(int status)
    {
        Assert.Null(EmailJourneyPreconditions.SkipReason(status, workerAnswered: true));
    }
}
