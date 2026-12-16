using DfE.CheckPerformanceData.Web.Session;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Time.Testing;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Session;

// The value that lets a sign-in round trip join a list without a second click. The join page
// issues it when it shows the sign-in link, and the return from sign-in uses it once. A link from
// another site cannot know it, so a forged link only ever opens the "join this list" page.
public sealed class ListJoinIntentsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(Now);
    private readonly FakeSession _session = new();

    private ListJoinIntents Sut() => new(_clock);

    [Fact]
    public void AnIssuedValue_IsAcceptedOnce_ForItsList()
    {
        var sut = Sut();
        var value = sut.Issue(_session, "ks4");

        Assert.True(sut.TryConsume(_session, "ks4", value));
        Assert.False(sut.TryConsume(_session, "ks4", value));
    }

    // A page value and a list value live apart, so a value for one never works for the other.
    [Fact]
    public void APageValue_IsBoundToItsPage_AndNotToAList()
    {
        var sut = Sut();
        var page = Guid.NewGuid();
        var value = sut.Issue(_session, ListJoinIntents.PageSubject(page));

        Assert.False(sut.TryConsume(_session, ListJoinIntents.PageSubject(Guid.NewGuid()), value));
        Assert.True(sut.TryConsume(_session, ListJoinIntents.PageSubject(page), value));
    }

    [Fact]
    public void APageValue_DoesNotWorkAsAListValue()
    {
        var sut = Sut();
        var value = sut.Issue(_session, ListJoinIntents.PageSubject(Guid.NewGuid()));

        Assert.False(sut.TryConsume(_session, "ks4", value));
    }

    [Fact]
    public void TheValue_IsRandom_AndLongEnoughNotToGuess()
    {
        var sut = Sut();
        var first = sut.Issue(_session, "ks4");
        var second = sut.Issue(new FakeSession(), "ks4");

        Assert.NotEqual(first, second);
        Assert.True(first.Length >= 32);
    }

    [Fact]
    public void TheListKey_IsMatchedIgnoringCase()
    {
        var sut = Sut();
        var value = sut.Issue(_session, "KS4");

        Assert.True(sut.TryConsume(_session, "ks4", value));
    }

    [Fact]
    public void AValueForAnotherList_IsRefused_AndKeptForItsOwnList()
    {
        var sut = Sut();
        var value = sut.Issue(_session, "ks4");

        Assert.False(sut.TryConsume(_session, "other", value));
        Assert.True(sut.TryConsume(_session, "ks4", value));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-the-value")]
    public void AWrongOrMissingValue_IsRefused_AndUsesUpTheIssuedOne(string? given)
    {
        var sut = Sut();
        var value = sut.Issue(_session, "ks4");

        Assert.False(sut.TryConsume(_session, "ks4", given));
        Assert.False(sut.TryConsume(_session, "ks4", value));
    }

    [Fact]
    public void AValueFromAnotherSession_IsRefused()
    {
        var sut = Sut();
        var value = sut.Issue(new FakeSession(), "ks4");

        Assert.False(sut.TryConsume(_session, "ks4", value));
    }

    [Fact]
    public void AValuePastItsLifetime_IsRefused()
    {
        var sut = Sut();
        var value = sut.Issue(_session, "ks4");

        _clock.Advance(ListJoinIntents.Lifetime + TimeSpan.FromSeconds(1));

        Assert.False(sut.TryConsume(_session, "ks4", value));
    }

    [Fact]
    public void AValueJustInsideItsLifetime_IsAccepted()
    {
        var sut = Sut();
        var value = sut.Issue(_session, "ks4");

        _clock.Advance(ListJoinIntents.Lifetime - TimeSpan.FromSeconds(1));

        Assert.True(sut.TryConsume(_session, "ks4", value));
    }

    [Fact]
    public void AStoredEntryThatCannotBeRead_IsRefused()
    {
        _session.Set(ListJoinIntents.SessionKey("ks4"), "garbage"u8.ToArray());

        Assert.False(Sut().TryConsume(_session, "ks4", "garbage"));
    }

    [Fact]
    public void ANewValue_ReplacesTheOldOne()
    {
        var sut = Sut();
        var old = sut.Issue(_session, "ks4");
        var latest = sut.Issue(_session, "ks4");

        Assert.False(sut.TryConsume(_session, "ks4", old));
        Assert.False(sut.TryConsume(_session, "ks4", latest));
    }

    internal sealed class FakeSession : ISession
    {
        private readonly Dictionary<string, byte[]> _store = new();
        public bool TryGetValue(string key, out byte[] value) => _store.TryGetValue(key, out value!);
        public void Set(string key, byte[] value) => _store[key] = value;
        public void Remove(string key) => _store.Remove(key);
        public void Clear() => _store.Clear();
        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool IsAvailable => true;
        public string Id => "test-session";
        public IEnumerable<string> Keys => _store.Keys;
    }
}
