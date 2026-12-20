namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Which members a filter selects. Replaces a bare "mailable only" toggle so the same
/// question ("who is on this list?") can be asked with the answer either narrowed to a sending
/// audience or widened to everyone the row count on the index promises.</summary>
public enum MailingListMemberStatus
{
    /// <summary>Confirmed and not suppressed — the audience a sending tool could actually use.</summary>
    Mailable,

    /// <summary>Every row, whatever its state.</summary>
    All,
    Unconfirmed,
    Suppressed
}
