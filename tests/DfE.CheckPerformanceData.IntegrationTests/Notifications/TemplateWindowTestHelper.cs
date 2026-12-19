using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Ends a template version's window in a test. The window rules refuse an end that is not in the
/// future, and the database rows are compared with the real clock, so a fake clock cannot move a
/// stored end into the past. The helper therefore ends the window a few seconds ahead, asserts the
/// schedule was accepted, then waits (polling the real clock) until the end has passed.
/// </summary>
internal static class TemplateWindowTestHelper
{
    // Wide enough that a slow build machine still gets the schedule call in before the end. If it does
    // not, the assertion on the outcome fails with the validation errors rather than the test
    // passing without ending the window.
    private static readonly TimeSpan Margin = TimeSpan.FromSeconds(5);

    public static async Task EndWindowAsync(IEmailTemplateService templates, Guid templateId, int versionId, DateTime? publishFromUtc)
    {
        var end = DateTime.UtcNow.Add(Margin);
        var outcome = await templates.ScheduleVersionAsync(templateId, versionId, publishFromUtc, end, "admin");

        Assert.True(
            outcome.Status == TemplateScheduleStatus.Scheduled,
            $"The window was not ended: {outcome.Status} {string.Join("; ", outcome.Errors.Select(e => e.Message))}");

        while (DateTime.UtcNow <= end.AddMilliseconds(50))
        {
            await Task.Delay(50);
        }
    }
}
