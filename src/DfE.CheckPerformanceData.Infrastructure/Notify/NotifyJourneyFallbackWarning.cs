using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

/// <summary>
/// Reports once, at startup, that the six journey emails and the DLQ alert are going through the
/// console fake rather than GOV.UK Notify — either because this environment's configuration
/// chooses the fake, or because it chose the real client but the configured API key is not
/// usable. Unlike the admin-configured module mail, the journey path has no runtime banner: it is
/// read once from configuration at composition time and cannot change without a restart, so a log
/// line at startup is the only place this can be said.
/// </summary>
internal sealed class NotifyJourneyFallbackWarning(
    bool useFakeConfigured, ILogger<NotifyJourneyFallbackWarning> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        logger.LogWarning(
            "Journey emails (submission confirmations, withdrawal notices, the DLQ alert) are " +
            "using the console fake, not GOV.UK Notify: {Reason}.",
            useFakeConfigured
                ? "Notify:UseFake is set"
                : "Notify:ApiKey is not set or is not a valid GOV.UK Notify key");

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
