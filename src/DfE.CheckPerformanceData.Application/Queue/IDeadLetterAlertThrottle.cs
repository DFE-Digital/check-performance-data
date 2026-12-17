namespace DfE.CheckPerformanceData.Application.Queue;

/// <summary>Limits the dead-letter email alert to one in each interval, across every worker and across restarts.</summary>
public interface IDeadLetterAlertThrottle
{
    /// <summary>Claims the right to send the alert. Only one of several workers that ask together gets it.</summary>
    /// <param name="nowUtc">The current time, in UTC. It becomes the time of the last alert when the claim is given.</param>
    /// <param name="interval">The least time between two alerts.</param>
    /// <param name="cancellationToken">Cancels the database work.</param>
    /// <returns><c>true</c> when the caller must send the alert; <c>false</c> when an alert was claimed within the interval.</returns>
    Task<bool> TryClaimAsync(DateTime nowUtc, TimeSpan interval, CancellationToken cancellationToken);

    /// <summary>Forgets the last alert, so that the next claim is given at once.</summary>
    /// <param name="cancellationToken">Cancels the database work.</param>
    Task ResetAsync(CancellationToken cancellationToken);
}
