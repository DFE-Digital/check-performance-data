namespace DfE.CheckPerformanceData.E2ETests.Helpers;

/// <summary>
/// Decides whether the email journey can run in this environment. It skips only when the
/// environment lacks a part: the development capture (<c>/dev/notify/emails</c> answers 404) or a
/// stack that says it starts no worker. A worker address that is set but does not answer is a
/// failure, not a skip: a dead worker must not read as "skipped". No Playwright types, so the unit
/// tests compile this file too.
/// </summary>
public static class EmailJourneyPreconditions
{
    /// <summary>
    /// The worker's health address, as the test runner reaches it. Set on the compose runner. A
    /// deployed environment without it is taken to run a worker. The value
    /// <see cref="NoWorkerValue"/> says the stack starts no worker.
    /// </summary>
    public const string WorkerHealthUrlVariable = "CPD_E2E_WORKER_HEALTH_URL";

    /// <summary>The value of <see cref="WorkerHealthUrlVariable"/> for a stack with no worker.</summary>
    public const string NoWorkerValue = "none";

    /// <param name="captureStatus">The HTTP status of <c>/dev/notify/emails</c> for an administrator.</param>
    /// <param name="workerAnswered">True when the worker's health address answered, false when it did
    /// not, null when no address is set.</param>
    /// <param name="workerDeclaredAbsent">True when the address is <see cref="NoWorkerValue"/>.</param>
    /// <returns>The reason to skip, or null to run.</returns>
    public static string? SkipReason(int captureStatus, bool? workerAnswered, bool workerDeclaredAbsent = false)
    {
        if (captureStatus == 404)
        {
            return "/dev/notify/emails is not available here. It needs Dev:ToolsEnabled, Notify:UseFake, " +
                   "a host that is not Production and no real Notify key in use.";
        }

        if (workerDeclaredAbsent)
        {
            return $"{WorkerHealthUrlVariable} is \"{NoWorkerValue}\": this stack starts no worker, and the " +
                   "outbox runs in the worker. Start the stack with the compose profile \"all\" to run this test.";
        }

        return null;
    }

    /// <summary>
    /// The failure to report when a worker address is set and nothing answers there, or null.
    /// </summary>
    public static string? FailureReason(bool? workerAnswered) =>
        workerAnswered == false
            ? $"The worker does not answer at {WorkerHealthUrlVariable}. The address is set, so a worker " +
              "is expected. The outbox runs in the worker, so no email can be sent."
            : null;

    /// <summary>
    /// Calls the worker's health address. <c>Answered</c> is null when no address is set (or the
    /// stack declares no worker), and false when the connection fails. <c>Status</c> is the HTTP
    /// status when the worker answered.
    /// </summary>
    public static async Task<(bool? Answered, int? Status, bool DeclaredAbsent)> WorkerHealthAsync()
    {
        var url = Environment.GetEnvironmentVariable(WorkerHealthUrlVariable);
        if (string.IsNullOrWhiteSpace(url)) return (null, null, false);
        if (string.Equals(url.Trim(), NoWorkerValue, StringComparison.OrdinalIgnoreCase)) return (null, null, true);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        try
        {
            using var response = await http.GetAsync(url);
            return (true, (int)response.StatusCode, false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (false, null, false);
        }
    }
}
