using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace DfE.CheckPerformanceData.Web.Session;

/// <summary>
/// The one-time value that lets the return from a sign-in join a mailing list without a second
/// click. The join page issues it when it shows a visitor who is not signed in the sign-in link,
/// and keeps it in that browser's session, bound to the list. The sign-in link carries it, and the
/// join page accepts it once on the way back.
/// </summary>
/// <remarks>
/// A link from another site cannot know the value, because only this browser's session holds it.
/// A forged link to the join page or to the sign-in route therefore only ever shows the page that
/// asks before it joins. The value cannot be bound to a user when it is issued, because nobody is
/// signed in yet: it is bound to the session and the list. A wrong value uses up the stored one, so
/// each issue allows one guess.
/// </remarks>
public sealed class ListJoinIntents(TimeProvider clock)
{
    /// <summary>Long enough for a sign-in at DfE Sign-in, short enough that an old tab cannot use it.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    private const char Separator = '|';

    public static string SessionKey(string listKey) =>
        "ListJoinIntent:" + listKey.Trim().ToLowerInvariant();

    /// <summary>Issues a new value for the list, and replaces any value issued before.</summary>
    public string Issue(ISession session, string listKey)
    {
        var value = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var expires = clock.GetUtcNow().Add(Lifetime).UtcTicks;
        session.SetString(SessionKey(listKey), value + Separator + expires.ToString(CultureInfo.InvariantCulture));
        return value;
    }

    /// <summary>
    /// True when <paramref name="value"/> is the live value issued for the list in this session.
    /// The stored value is removed on every call for the list, so it works once at most.
    /// </summary>
    public bool TryConsume(ISession session, string listKey, string? value)
    {
        var key = SessionKey(listKey);
        var stored = session.GetString(key);
        if (stored is null) return false;
        session.Remove(key);

        if (string.IsNullOrEmpty(value)) return false;

        var parts = stored.Split(Separator);
        if (parts.Length != 2
            || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var expiresTicks)
            || clock.GetUtcNow().UtcTicks > expiresTicks)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(parts[0]), Encoding.UTF8.GetBytes(value));
    }
}
