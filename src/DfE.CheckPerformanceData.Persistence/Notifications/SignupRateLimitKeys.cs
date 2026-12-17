using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// The rate-limit keys of the open sign-up forms. Sign-up counts against them, and erasure forgets
/// the address keys, so both build them here and cannot drift apart.
/// </summary>
public static class SignupRateLimitKeys
{
    /// <summary>The key for one client of the form.</summary>
    public static string Client(string clientKey) => $"signup:client:{clientKey}";

    /// <summary>The one key that counts every sign-up that passed the other limits.</summary>
    public const string ServiceWide = "signup:service";

    /// <summary>The key for one mailbox in the short window.</summary>
    public static string Address(string mailbox) => $"signup:addr:{mailbox}";

    /// <summary>The key for one mailbox in the day window.</summary>
    public static string AddressDay(string mailbox) => $"signup:addr-day:{mailbox}";

    /// <summary>
    /// Every address key that sign-up writes for an address. The keys count against the mailbox
    /// (<see cref="EmailAddressNormaliser.MailboxKey"/>), not the address as typed.
    /// </summary>
    public static IReadOnlyList<string> ForAddress(string address)
    {
        var mailbox = EmailAddressNormaliser.MailboxKey(address);
        return [Address(mailbox), AddressDay(mailbox)];
    }
}
