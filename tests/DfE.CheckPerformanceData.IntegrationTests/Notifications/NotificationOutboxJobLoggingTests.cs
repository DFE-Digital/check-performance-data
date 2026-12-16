using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Notify error text can repeat the address the email went to. The drain logs the exception type
/// and a masked message, never the exception itself, and stores only masked error text.
/// </summary>
public sealed partial class NotificationOutboxJobTests
{
    private const string LeakedAddress = "someone@example.test";

    private sealed class CapturingLogger : ILogger<NotificationOutboxJob>
    {
        private readonly List<(string Message, Exception? Exception)> _entries = [];
        public IReadOnlyList<(string Message, Exception? Exception)> Entries
        {
            get { lock (_entries) return [.. _entries]; }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (_entries) _entries.Add((formatter(state, exception), exception));
        }
    }

    private static void AssertNoLogHoldsTheAddress(CapturingLogger logger)
    {
        Assert.NotEmpty(logger.Entries);
        foreach (var (message, exception) in logger.Entries)
        {
            Assert.DoesNotContain(LeakedAddress, message);
            Assert.Null(exception);
        }
    }

    [Fact]
    public async Task ASendThatThrowsWithTheAddress_IsLoggedAndStoredWithoutIt()
    {
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException($"could not reach {LeakedAddress}"));
        var sendId = await SeedSendAsync(watchers: 1);
        var logger = new CapturingLogger();
        await using var services = BuildServices(logger: logger);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        AssertNoLogHoldsTheAddress(logger);
        var row = await RowAsync(sendId);
        Assert.DoesNotContain(LeakedAddress, row.LastError ?? string.Empty);
    }

    [Fact]
    public async Task ALookupThatThrowsWithTheAddress_IsLoggedAndStoredWithoutIt()
    {
        MailerAnswers(Unclear, Sent);
        _lookup.FindAcceptedAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task<NotifyAcceptedMessage?>>(_ => throw new InvalidOperationException($"no answer for {LeakedAddress}"));
        var sendId = await SeedSendAsync(watchers: 1);
        var logger = new CapturingLogger();
        await using var services = BuildServices(logger: logger);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);
        await MakeDueAsync(sendId);
        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        AssertNoLogHoldsTheAddress(logger);
        var row = await RowAsync(sendId);
        Assert.DoesNotContain(LeakedAddress, row.LastError ?? string.Empty);
    }
}
