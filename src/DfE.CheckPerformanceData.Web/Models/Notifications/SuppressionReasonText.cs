using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

/// <summary>Turns a stored suppression reason into the words an administrator reads.</summary>
public static class SuppressionReasonText
{
    public static string For(string reason) => reason switch
    {
        SuppressionReasons.PermanentFailure => "Email address does not exist (permanent failure)",
        SuppressionReasons.RepeatedTemporaryFailure => "Three failed deliveries in a row",
        SuppressionReasons.Manual => "Turned off by an administrator",
        _ => reason
    };
}
