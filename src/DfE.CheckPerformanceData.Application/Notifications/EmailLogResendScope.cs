namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Marks the email log rows written inside it as resends of one earlier entry. The row is written
/// deep inside the senders (through <see cref="IEmailLog.RecordAsync"/>), not by whoever asked for
/// the resend, so the link travels as ambient state rather than as an extra argument on every
/// sender signature. It flows with the async call chain and is restored when disposed, so scopes
/// nest and never leak to other requests.
/// </summary>
public static class EmailLogResendScope
{
    private static readonly AsyncLocal<Guid?> Original = new();

    /// <summary>The entry being resent by the current call chain, or null outside a resend.</summary>
    public static Guid? Current => Original.Value;

    public static IDisposable Begin(Guid originalId)
    {
        var previous = Original.Value;
        Original.Value = originalId;
        return new Restore(previous);
    }

    private sealed class Restore(Guid? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Original.Value = previous;
        }
    }
}
