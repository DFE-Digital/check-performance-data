namespace DfE.CheckPerformanceData.Application.Notifications;

public enum EmailLogResendStatus
{
    /// <summary>GOV.UK Notify accepted the new attempt.</summary>
    Sent,

    /// <summary>The new attempt was deliberately not sent; the detail says why.</summary>
    NotSent,

    /// <summary>The new attempt got an error back; the detail carries it.</summary>
    Failed,

    /// <summary>There is no such row in the email log. Nothing was attempted.</summary>
    NotFound,

    /// <summary>The row cannot be rebuilt, a check refused the resend (the detail says which), or
    /// the row was resent moments ago. Nothing was attempted.</summary>
    NotResendable
}
