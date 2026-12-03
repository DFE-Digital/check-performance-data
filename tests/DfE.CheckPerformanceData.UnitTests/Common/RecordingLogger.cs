using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Application.UnitTests.Common;

public sealed record RecordedLog(LogLevel Level, EventId EventId, string Message)
{
    public Exception? Exception { get; init; }

    public IReadOnlyList<string> PropertyNames { get; init; } = [];

    public static RecordedLog From<TState>(
        LogLevel level, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter) =>
        new(level, eventId, formatter(state, exception))
        {
            Exception = exception,
            PropertyNames = state is IReadOnlyList<KeyValuePair<string, object?>> pairs
                ? pairs.Select(p => p.Key).Where(k => k != "{OriginalFormat}").Order(StringComparer.Ordinal).ToList()
                : [],
        };
}

// Records the level, event id, rendered message, exception and property names of every log call.
// Asserting those through an NSubstitute ILogger is awkward (the generic TState), and the
// access-refusal tests need the first three: the level is the alerting contract, the event id is
// the one name Logit searches for, and the message is where personal data would leak if anyone
// "improved" a template.
public sealed class RecordingLogger<T> : ILogger<T>
{
    private readonly List<RecordedLog> _entries = [];

    public IReadOnlyList<RecordedLog> Entries => _entries;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
        Exception? exception, Func<TState, Exception?, string> formatter)
        => _entries.Add(RecordedLog.From(logLevel, eventId, state, exception, formatter));
}
