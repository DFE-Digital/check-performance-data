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
    /// The stored address the suppression flag sits on. Address-level: a bounce recorded against a
    /// different row sharing this address (a second DfE Sign-in account, or an anonymous row not
    /// yet merged in) pauses this person's mail too.
    /// </summary>
    public string? SuppressedEmail { get; init; }

    /// <summary>Why the address is suppressed — drives which of two very different messages the
    /// preferences page shows: a bounce ("we could not deliver") or an administrator's manual
    /// turn-off, which is not evidence of a bad address.</summary>
    public string? SuppressionReason { get; init; }

    /// <summary>One of <see cref="DigestCadences"/>. Immediate when there is no subscriber row.</summary>
    public string Cadence { get; init; } = DigestCadences.Immediate;

    public bool IsSuppressed => SuppressedAtUtc is not null;
}

public sealed record FollowedPage(Guid PageNodeId, string Title, string Path, DateTime SinceUtc);

public sealed record JoinedList(Guid MailingListId, string Key, string Name, DateTime SinceUtc);
