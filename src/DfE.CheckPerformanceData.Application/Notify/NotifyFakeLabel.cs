namespace DfE.CheckPerformanceData.Application.Notify;

/// <summary>
/// The one wording that names the console fake. The admin status line and the banner of a test
/// email both use it, so the two never say different things.
/// </summary>
public static class NotifyFakeLabel
{
    public const string Text = "Console fake: emails are logged, not sent";
}
