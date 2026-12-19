using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

// Log lines for the sign-in step that joins the subscriber rows of a person. That step handles
// an email address, so a failure logs the exception type and a masked message, never the
// exception: its message or an inner exception can hold the address.
internal static class NotificationIdentityLog
{
    public static void ReconcileFailed(ILogger logger, Exception ex) =>
        logger.LogWarning(
            "Failed to reconcile notification subscriber identities. {ExceptionType}: {Error}",
            ex.GetType().Name, SendErrorText.Redact(ex.Message));
}
