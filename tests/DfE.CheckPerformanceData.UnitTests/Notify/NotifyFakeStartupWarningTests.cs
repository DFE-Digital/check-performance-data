using DfE.CheckPerformanceData.Infrastructure.Notify;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

// A deployed environment running the console fake now looks, from the outside, exactly like
// one working correctly: subscribers confirm, publish-and-notify enqueues, the outbox drains
// to "Sent" — nobody is ever emailed, and until this warning nothing on screen or in the logs
// said so (see the composition tests for where it is registered).
public sealed class NotifyFakeStartupWarningTests
{
    [Fact]
    public async Task StartAsync_LogsAWarningNamingTheFake()
    {
        var logger = Substitute.For<ILogger<NotifyFakeStartupWarning>>();
        var sut = new NotifyFakeStartupWarning(logger);

        await sut.StartAsync(CancellationToken.None);

        logger.Received(1).Log(
            LogLevel.Warning,
            Arg.Any<EventId>(),
            Arg.Is<object>(o => o.ToString()!.Contains("GOV.UK Notify") && o.ToString()!.Contains("fake")),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
    }

    [Fact]
    public async Task StopAsync_DoesNotThrow()
    {
        var logger = Substitute.For<ILogger<NotifyFakeStartupWarning>>();
        var sut = new NotifyFakeStartupWarning(logger);

        await sut.StopAsync(CancellationToken.None);
    }
}
