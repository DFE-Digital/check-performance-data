using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.UnitTests.Common;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notify;

// A warning on a path that handles an address must not carry the whole exception: its message or
// an inner exception may hold the address, and the log sinks are shared.
public sealed class ExceptionLogRedactionTests
{
    private const string Address = "person.one@example.org";

    [Fact]
    public void ReconcileFailure_LogsTheTypeAndARedactedMessage_NotTheException()
    {
        var logger = new RecordingLogger<ExceptionLogRedactionTests>();

        NotificationIdentityLog.ReconcileFailed(
            logger, new InvalidOperationException($"duplicate key for {Address}", new Exception(Address)));

        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Null(entry.Exception);
        Assert.DoesNotContain(Address, entry.Message);
        Assert.Contains("InvalidOperationException", entry.Message);
    }

    [Fact]
    public async Task EmailLogRecordingFailure_LogsTheTypeAndARedactedMessage_NotTheException()
    {
        var logger = new RecordingLogger<ExceptionLogRedactionTests>();
        var log = Substitute.For<IEmailLog>();
        log.RecordAsync(Arg.Any<EmailLogRecord>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new InvalidOperationException($"insert failed for {Address}"));

        await log.TryRecordAsync(new EmailLogRecord(
            EmailLogSource.Module, "welcome", Address, "Subject", null, new Dictionary<string, object?>(), null, null,
            EmailLogOutcome.Sent, null, null), logger);

        var entry = Assert.Single(logger.Entries);
        Assert.Null(entry.Exception);
        Assert.DoesNotContain(Address, entry.Message);
        Assert.Contains("InvalidOperationException", entry.Message);
    }
}
