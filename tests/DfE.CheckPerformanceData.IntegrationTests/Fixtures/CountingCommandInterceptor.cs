using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace DfE.CheckPerformanceData.IntegrationTests.Fixtures;

/// <summary>
/// Records the text of every reader command EF runs, so a test can assert how many queries a call
/// issued whatever the row count.
/// </summary>
public sealed class CountingCommandInterceptor : DbCommandInterceptor
{
    private readonly ConcurrentQueue<string> _commands = new();

    /// <summary>Every command text seen so far, oldest first.</summary>
    public IReadOnlyList<string> Commands => _commands.ToArray();

    public int CountContaining(string fragment) =>
        _commands.Count(c => c.Contains(fragment, StringComparison.Ordinal));

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        _commands.Enqueue(command.CommandText);
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        _commands.Enqueue(command.CommandText);
        return base.ReaderExecuting(command, eventData, result);
    }
}
