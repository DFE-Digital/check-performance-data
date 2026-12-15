namespace DfE.CheckPerformanceData.E2ETests.Helpers;

/// <summary>
/// Decides whether the email journey can run in this environment. It skips only when the
/// environment lacks a part: the development capture (<c>/dev/notify/emails</c> answers 404) or
/// the worker. Anything else runs, so a stack with a broken worker or a broken endpoint fails.
/// No Playwright types, so the unit tests compile this file too.
/// </summary>
public static class EmailJourneyPreconditions
{
    /// <summary>
    /// The worker's health address, as the test runner reaches it. Set on the compose runner. A
    /// deployed environment without it is taken to run a worker.
    /// </summary>
    public const string WorkerHealthUrlVariable = "CPD_E2E_WORKER_HEALTH_URL";

    /// <param name="captureStatus">The HTTP status of <c>/dev/notify/emails</c> for an administrator.</param>
    /// <param name="workerAnswered">True when the worker's health address answered, false when it did
    /// not, null when no address is set.</param>
    /// <returns>The reason to skip, or null to run.</returns>
    public static string? SkipReason(int captureStatus, bool? workerAnswered)
    {
        if (captureStatus == 404)
        {
            return "/dev/notify/emails is not available here. It needs Dev:ToolsEnabled, Notify:UseFake, " +
                   "a host that is not Production and no real Notify key in use.";
        }

        if (workerAnswered == false)
        {
            return $"The worker does not answer at {WorkerHealthUrlVariable}. The outbox runs in the worker. " +
                   "Start the stack with the compose profile \"all\" to run this test.";
        }

        return null;
    }

    /// <summary>
    /// Calls the worker's health address. <c>Answered</c> is null when no address is set, and
    /// false when the connection fails. <c>Status</c> is the HTTP status when the worker answered.
    /// </summary>
    public static async Task<(bool? Answered, int? Status)> WorkerHealthAsync()
    {
        var url = Environment.GetEnvironmentVariable(WorkerHealthUrlVariable);
        if (string.IsNullOrWhiteSpace(url)) return (null, null);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        try
        {
            using var response = await http.GetAsync(url);
            return (true, (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (false, null);
        }
    }
}
