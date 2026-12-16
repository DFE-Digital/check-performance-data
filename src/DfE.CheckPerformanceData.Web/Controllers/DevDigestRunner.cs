using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Web.Controllers;

// The scheduled gather records a run for each period, also when nothing was held, so a second
// gather in the same period does nothing. This runner forgets the runs of the one cadence and then
// runs the real gather. The other cadence keeps its runs. Only DevNotifyDigestController calls it,
// behind Dev:ToolsEnabled and the production guard.
public sealed class DevDigestRunner(IPortalDbContext dbContext, INotificationDigestGatherer gatherer) : IDevDigestRunner
{
    public async Task<DigestGatherResult> RunNowAsync(string cadence, CancellationToken cancellationToken = default)
    {
        if (cadence is not (DigestCadence.Daily or DigestCadence.Weekly))
        {
            throw new ArgumentOutOfRangeException(nameof(cadence), cadence, "A summary is Daily or Weekly.");
        }

        await dbContext.NotificationDigestRuns.Where(r => r.Cadence == cadence).ExecuteDeleteAsync(cancellationToken);
        return await gatherer.RunCadenceAsync(cadence, cancellationToken);
    }
}
