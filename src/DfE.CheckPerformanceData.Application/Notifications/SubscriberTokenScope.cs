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
    UnsubscribeAll,

    /// <summary>
    /// Prove control of an address typed into an open signup form. Appended last so existing stored
    /// values are unmoved. Unlike the unsubscribe scopes this one IS single-use and does expire:
    /// it grants joining a list, so a leaked link is worth something, whereas an unsubscribe link
    /// only ever takes something away.
    /// </summary>
    ConfirmAddress,

    /// <summary>
    /// Open the preferences page of a subscriber with no DfE Sign-in account, and stop each page or
    /// list from it. Appended last for the same reason as <see cref="ConfirmAddress"/>. It is not
    /// single-use, like an unsubscribe link, because it travels in emails too. It lasts for the link
    /// lifetime (<c>Notifications:LinkLifetimeMonths</c>).
    /// </summary>
    ManagePreferences,

    /// <summary>
    /// Stop emails about every page the address follows and keep its mailing lists. Sent in a digest
    /// email, where "stop everything" would also drop lists the person chose to stay on. Appended last
    /// so existing stored values are unmoved. Like the other unsubscribe scopes it is not single-use
    /// </summary>
    UnsubscribeAllPages
}
