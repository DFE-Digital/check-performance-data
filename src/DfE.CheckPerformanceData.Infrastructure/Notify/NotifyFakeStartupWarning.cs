using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

/// <summary>
/// Reports, once, as the host starts, that GOV.UK Notify is running on the console fake.
/// </summary>
/// <remarks>
/// The fake makes every notification surface work with no Notify account at all, which is
/// exactly right for local development — but a deployed environment where it is active by
/// mistake now looks, from the outside, like a working mail system: subscribers confirm,
/// publish-and-notify enqueues, the outbox drains to "Sent". Nobody is ever emailed, and
/// nothing said so until this. Registered only on the fake path in AddNotifyService, alongside
/// the client it is warning about — see NotifyServiceCompositionTests for the registration
/// guard and WebHostCompositionTests/WorkerHostCompositionTests for the hosts it runs in.
/// </remarks>
public sealed class NotifyFakeStartupWarning(ILogger<NotifyFakeStartupWarning> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        logger.LogWarning(
            "GOV.UK Notify is running on the console fake: every notification feature works, " +
            "but emails are logged, not sent. Set Notify:UseFake=false with a real template id " +
            "and API key to send through Notify — see docs/notify-configuration.md.");

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
