namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Everything a person follows, for the preferences page.</summary>
public sealed record SubscriptionPreferences
{
    public required IReadOnlyList<FollowedPage> Pages { get; init; }
    public required IReadOnlyList<JoinedList> Lists { get; init; }

    /// <summary>False when this person has no subscriber row at all — the common case.</summary>
    public required bool HasAnySubscription { get; init; }

    /// <summary>Set when this person's address is suppressed — nothing is being sent to it.</summary>
    public DateTime? SuppressedAtUtc { get; init; }

    /// <summary>
    /// The stored address the suppression actually applies to. Not necessarily the same address the
    /// caller's current claims report — a sign-in can move a person onto a new address after their
    /// old one was suppressed, and the warning must name the one that bounced, not the one they use
    /// now.
    /// </summary>
    public string? SuppressedEmail { get; init; }

    public bool IsSuppressed => SuppressedAtUtc is not null;
}

public sealed record FollowedPage(Guid PageNodeId, string Title, string Path, DateTime SinceUtc);

public sealed record JoinedList(Guid MailingListId, string Key, string Name, DateTime SinceUtc);
