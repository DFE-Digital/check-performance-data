using System.Diagnostics.CodeAnalysis;
using DfE.CheckPerformanceData.Web.Impersonation;
using Microsoft.AspNetCore.Http;

namespace DfE.CheckPerformanceData.Application.UnitTests.Impersonation;

public sealed class LongLivedReadSessionTests
{
    private const string Stored = "stored";
    private const string Missing = "missing";

    [Fact]
    public void Set_is_refused()
    {
        var inner = new FakeSession(Stored);

        Assert.Throws<InvalidOperationException>(() => new LongLivedReadSession(inner).Set(Missing, [1]));
        Assert.Equal(0, inner.Changes);
    }

    [Fact]
    public void Remove_of_a_stored_key_is_refused()
    {
        var inner = new FakeSession(Stored);

        Assert.Throws<InvalidOperationException>(() => new LongLivedReadSession(inner).Remove(Stored));
        Assert.Equal(0, inner.Changes);
    }

    [Fact]
    public void Remove_of_a_missing_key_changes_nothing()
    {
        var inner = new FakeSession(Stored);

        new LongLivedReadSession(inner).Remove(Missing);

        Assert.Equal(0, inner.Changes);
    }

    [Fact]
    public void Clear_of_a_session_with_keys_is_refused()
    {
        var inner = new FakeSession(Stored);

        Assert.Throws<InvalidOperationException>(() => new LongLivedReadSession(inner).Clear());
        Assert.Equal(0, inner.Changes);
    }

    [Fact]
    public void Clear_of_an_empty_session_changes_nothing()
    {
        var inner = new FakeSession();

        new LongLivedReadSession(inner).Clear();

        Assert.Equal(0, inner.Changes);
    }

    [Fact]
    public async Task Reads_and_commit_reach_the_inner_session()
    {
        var inner = new FakeSession(Stored);
        var session = new LongLivedReadSession(inner);

        Assert.True(session.TryGetValue(Stored, out var value));
        Assert.Equal(FakeSession.Value, value);
        Assert.False(session.TryGetValue(Missing, out _));
        Assert.Equal([Stored], session.Keys);
        Assert.Equal(inner.Id, session.Id);
        Assert.True(session.IsAvailable);
        await session.LoadAsync();
        await session.CommitAsync();
        Assert.Equal(1, inner.Loads);
        Assert.Equal(1, inner.Commits);
        Assert.Equal(0, inner.Changes);
    }

    private sealed class FakeSession(params string[] keys) : ISession
    {
        public static readonly byte[] Value = [7];
        private readonly Dictionary<string, byte[]> _values = keys.ToDictionary(k => k, _ => Value);

        public int Changes { get; private set; }
        public int Commits { get; private set; }
        public int Loads { get; private set; }
        public bool IsAvailable => true;
        public string Id => "session";
        public IEnumerable<string> Keys => _values.Keys;

        public void Clear()
        {
            Changes++;
            _values.Clear();
        }

        public Task CommitAsync(CancellationToken cancellationToken = default)
        {
            Commits++;
            return Task.CompletedTask;
        }

        public Task LoadAsync(CancellationToken cancellationToken = default)
        {
            Loads++;
            return Task.CompletedTask;
        }

        public void Remove(string key)
        {
            Changes++;
            _values.Remove(key);
        }

        public void Set(string key, byte[] value)
        {
            Changes++;
            _values[key] = value;
        }

        public bool TryGetValue(string key, [NotNullWhen(true)] out byte[]? value) =>
            _values.TryGetValue(key, out value);
    }
}
