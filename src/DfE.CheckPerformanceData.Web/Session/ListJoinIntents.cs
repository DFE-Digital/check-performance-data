using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace DfE.CheckPerformanceData.Web.Session;

/// <summary>
/// The one-time value that lets the return from a sign-in follow a page or join a mailing list
/// without a second click. The visitor's click on "sign in" is a POST. That POST issues the value
/// and keeps it in the browser's session, bound to the list or the page. The return URL carries
/// it, and the page it returns to accepts it once.
/// </summary>
/// <remarks>
/// A link from another site cannot know the value, because only this browser's session holds it.
/// A forged link therefore only ever shows the page that asks before it acts. The value cannot be
/// bound to a user when it is issued, because nobody is signed in yet: it is bound to the session
/// and to the subject (a list key, or a page from <see cref="PageSubject"/>). A wrong value uses up
/// the stored one, so each issue allows one guess.
/// </remarks>
public sealed class ListJoinIntents(TimeProvider clock)
{
    /// <summary>Long enough for a sign-in at DfE Sign-in, short enough that an old tab cannot use it.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    private const char Separator = '|';

    /// <summary>The subject for a page. A list key cannot contain a colon, so it never clashes with one.</summary>
    public static string PageSubject(Guid page) => "page:" + page.ToString("D");

    public static string SessionKey(string subject) =>
        "ListJoinIntent:" + subject.Trim().ToLowerInvariant();

    /// <summary>Issues a new value for the subject, and replaces any value issued before.</summary>
    public string Issue(ISession session, string subject)
    {
        var value = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var expires = clock.GetUtcNow().Add(Lifetime).UtcTicks;
        session.SetString(SessionKey(subject), value + Separator + expires.ToString(CultureInfo.InvariantCulture));
        return value;
    }

    /// <summary>
    /// True when <paramref name="value"/> is the live value issued for the subject in this session.
    /// The stored value is removed on every call for the subject, so it works once at most.
    /// </summary>
    public bool TryConsume(ISession session, string subject, string? value)
    {
        var key = SessionKey(subject);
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
