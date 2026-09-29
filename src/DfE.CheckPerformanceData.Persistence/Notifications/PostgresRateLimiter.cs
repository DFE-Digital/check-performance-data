using System.Security.Cryptography;
using System.Text;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Fixed-window rate limiting in one atomic statement: a window opens at the first attempt against a
// key and resets once it has elapsed, rather than continuously sliding.
//
// The whole point is that it cannot be raced. A read-modify-write over IDistributedCache would let
// N parallel requests all read the same count and all pass, and what is being limited here is how
// many emails a stranger can make this service send to an address of their choosing — so losing that
// race has a real-world cost rather than a cosmetic one.
//
// INSERT ... ON CONFLICT DO UPDATE ... RETURNING does the read, the window roll and the increment in
// a single round trip, under the row lock Postgres takes for the conflicting row. Concurrent callers
// serialise on that row and each sees a distinct count.
public sealed class PostgresRateLimiter : IRateLimiter
{
    private readonly IPortalDbContext _dbContext;

    public PostgresRateLimiter(IPortalDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<RateLimitDecision> AcquireAsync(
        string key, int limit, TimeSpan window, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;

        // A limit of zero or less disables the check rather than blocking everything — an operator
        // clearing a setting should not take the feature offline. Nothing is written, so a disabled
        // limit costs no row.
        if (limit <= 0) return new RateLimitDecision(true, 0, now, now);

        var cutoff = now - window;
        var hashed = HashKey(key);

        // Counting continues past the limit deliberately: someone who keeps hammering should not
        // slide back under it the moment their earliest attempt ages out.
        // ToListAsync rather than SingleAsync: an INSERT ... RETURNING is not composable, and
        // SingleAsync would wrap it in a subquery with a LIMIT, which Postgres rejects.
        var rows = await _dbContext.Database
            .SqlQuery<RateLimitRow>($"""
                INSERT INTO notification_rate_limits (key, window_start_utc, count)
                VALUES ({hashed}, {now}, 1)
                ON CONFLICT (key) DO UPDATE SET
                    count = CASE
                        WHEN notification_rate_limits.window_start_utc <= {cutoff} THEN 1
                        ELSE notification_rate_limits.count + 1
                    END,
                    window_start_utc = CASE
                        WHEN notification_rate_limits.window_start_utc <= {cutoff} THEN {now}
                        ELSE notification_rate_limits.window_start_utc
                    END
                RETURNING count AS "Count", window_start_utc AS "WindowStartUtc"
                """)
            .ToListAsync(cancellationToken);

        var row = rows[0];
        var windowStart = DateTime.SpecifyKind(row.WindowStartUtc, DateTimeKind.Utc);
        return new RateLimitDecision(row.Count <= limit, row.Count, windowStart, windowStart + window);
    }

    public async Task<bool> TryAcquireAsync(
        string key, int limit, TimeSpan window, CancellationToken cancellationToken = default) =>
        (await AcquireAsync(key, limit, window, cancellationToken)).Allowed;

    public async Task ForgetAsync(string key, CancellationToken cancellationToken = default)
    {
        var hashed = HashKey(key);
        await _dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM notification_rate_limits WHERE key = {hashed}", cancellationToken);
    }

    // Npgsql maps "timestamp with time zone" back with Kind Utc already, but SqlQuery<T>'s raw
    // ADO.NET mapping does not carry that through — DateTime.SpecifyKind above is what actually
    // fixes it up; this record is just the shape RETURNING is projected into.
    private sealed record RateLimitRow(int Count, DateTime WindowStartUtc);

    // The key can be an email address, so it is hashed before it reaches the table. A rate-limit
    // counter is not a place to accumulate a list of addresses people have tried to sign up.
    private static string HashKey(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
}
