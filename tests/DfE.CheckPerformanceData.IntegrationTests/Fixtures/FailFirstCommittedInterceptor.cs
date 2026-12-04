using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace DfE.CheckPerformanceData.IntegrationTests.Fixtures;

/// <summary>
/// Forces one retry after a commit that worked. The first commit reaches the server, then a 40001
/// is thrown, as when the connection drops before the server's answer arrives. The data is
/// committed but the caller sees a failure. Every later commit runs.
/// </summary>
public sealed class FailFirstCommittedInterceptor : DbTransactionInterceptor
{
    private int _commits;

    /// <summary>How many commits EF finished, including the one that was reported as failed.</summary>
    public int Commits => _commits;

    public override Task TransactionCommittedAsync(
        DbTransaction transaction, TransactionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        if (Interlocked.Increment(ref _commits) == 1)
        {
            throw new PostgresException(
                "forced serialization failure after commit (test)", "ERROR", "ERROR", PostgresErrorCodes.SerializationFailure);
        }

        return base.TransactionCommittedAsync(transaction, eventData, cancellationToken);
    }
}
