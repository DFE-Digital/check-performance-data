using System.Globalization;
using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Repositories;

/// <summary>Keeps the time of the last alert in the settings table, so it needs no table of its own.</summary>
public sealed class DeadLetterAlertThrottle(IPortalDbContext context) : IDeadLetterAlertThrottle
{
    /// <summary>The settings row that holds the time. It is not an editable setting, so it is not in <c>SettingDefinitions</c>.</summary>
    public const string LastSentAtKey = "Dlq:AlertLastSentAtUtc";

    /// <inheritdoc cref="IDeadLetterAlertThrottle.TryClaimAsync(DateTime, TimeSpan, CancellationToken)" />
    public async Task<bool> TryClaimAsync(DateTime nowUtc, TimeSpan interval, CancellationToken cancellationToken)
    {
        var lastSentAt = nowUtc.ToString("O", CultureInfo.InvariantCulture);
        var dueBefore = nowUtc - interval;

        var claimed = await context.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "Settings" ("Key", "Value")
            VALUES ({LastSentAtKey}, {lastSentAt})
            ON CONFLICT ("Key") DO UPDATE SET "Value" = EXCLUDED."Value"
            WHERE "Settings"."Value"::timestamptz <= {dueBefore}
            """,
            cancellationToken);

        return claimed == 1;
    }

    /// <inheritdoc cref="IDeadLetterAlertThrottle.ResetAsync(CancellationToken)" />
    public Task ResetAsync(CancellationToken cancellationToken) =>
        context.Settings
            .Where(s => s.Key == LastSentAtKey)
            .ExecuteDeleteAsync(cancellationToken);
}
