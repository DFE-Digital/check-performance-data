namespace DfE.CheckPerformanceData.Application.Notify;

public enum NotifyChannelPurpose
{
    /// <summary>Confirmations, page-change notices, template tests, the admin test email —
    /// governed by the sending switch and whatever mode is in effect.</summary>
    Delivery,

    /// <summary>The email-template admin area's preview pane. Uses the real client whenever a
    /// key exists, ignoring the switch, because a preview sends nothing.</summary>
    Preview,

    /// <summary>Delivery-status polling. Same reasoning as Preview — reading a status sends
    /// nothing either.</summary>
    Status
}
