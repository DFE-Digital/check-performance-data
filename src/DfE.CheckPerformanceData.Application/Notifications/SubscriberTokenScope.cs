namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// What a subscriber token authorises. Persisted by name so adding a scope never renumbers the
/// existing rows, and checked on redemption so a token cannot be replayed against a different
/// surface than the one it was minted for.
/// </summary>
public enum SubscriberTokenScope
{
    /// <summary>Stop emails about one page.</summary>
    UnsubscribePage,

    /// <summary>Leave one mailing list.</summary>
    UnsubscribeList,

    /// <summary>Stop everything.</summary>
    UnsubscribeAll
}
