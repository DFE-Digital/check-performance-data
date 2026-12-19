namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Names who caused the email log rows written inside it: the signed-in admin who pressed a send
/// button, the admin who resent an entry, or whoever started a page-change send. The row is written
/// deep inside the senders (through <see cref="IEmailLog.RecordAsync"/>), which are singletons and
/// do not know the user, so the name travels as ambient state, the same way
/// <see cref="EmailLogResendScope"/> carries the entry being resent. It flows with the async call
/// chain and is restored when disposed, so scopes nest and never leak to other requests. Emails the
/// service sends on its own are written outside any scope and have no sender.
/// </summary>
public static class EmailLogSentByScope
{
    private static readonly AsyncLocal<string?> Sender = new();

    /// <summary>The sender for the current call chain, or null outside a scope.</summary>
    public static string? Current => Sender.Value;

    /// <summary>A blank name is the same as no name: the row is stored as an automatic email.</summary>
    public static IDisposable Begin(string? sentBy)
    {
        var previous = Sender.Value;
        Sender.Value = string.IsNullOrWhiteSpace(sentBy) ? null : sentBy.Trim();
        return new Restore(previous);
    }

    private sealed class Restore(string? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Sender.Value = previous;
        }
    }
}
