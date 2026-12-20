using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Controllers;

// The scheduled gather records a run for each period, also when nothing was held, so a second
// gather in the same period does nothing. This runner asks the gatherer to run the period that is
// due again. The gatherer forgets that one period's run inside its own transaction. The other
// cadence and other periods keep their runs. Only DevNotifyDigestController calls it, behind
// Dev:ToolsEnabled, the production guard and the no-real-key guard.
public sealed class DevDigestRunner(INotificationDigestGatherer gatherer) : IDevDigestRunner
{
    public Task<DigestGatherResult> RunNowAsync(string cadence, CancellationToken cancellationToken = default)
    {
        if (cadence is not (DigestCadence.Daily or DigestCadence.Weekly))
        {
            throw new ArgumentOutOfRangeException(nameof(cadence), cadence, "A summary is Daily or Weekly.");
        }

        return gatherer.RunCadenceAgainAsync(cadence, cancellationToken);
    }
}
