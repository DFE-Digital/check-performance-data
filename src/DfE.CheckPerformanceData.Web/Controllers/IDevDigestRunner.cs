using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Web.Controllers;

/// <summary>Runs a summary gather now for one cadence. For development and end-to-end tests only.</summary>
public interface IDevDigestRunner
{
    /// <summary>Gathers <paramref name="cadence"/> (Daily or Weekly) now, whatever the schedule recorded before.</summary>
    Task<DigestGatherResult> RunNowAsync(string cadence, CancellationToken cancellationToken = default);
}
