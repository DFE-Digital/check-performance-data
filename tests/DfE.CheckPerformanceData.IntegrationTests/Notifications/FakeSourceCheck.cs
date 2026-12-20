using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// A sign-up source check for tests. Every page is open for a follow or a list join by default. Set
/// <see cref="Open"/> to false to close them, as an editor does by turning on "sign-in only" or
/// unpublishing the page.
/// </summary>
internal sealed class FakeSourceCheck : IOpenSignupSourceCheck
{
    public bool Open { get; set; } = true;

    /// <summary>Source pages that no longer offer the list, while others still do.</summary>
    public HashSet<Guid> ClosedSources { get; } = [];

    /// <summary>Whether the live widget asks for names, as the editor can change it at any time.</summary>
    public bool AskName { get; set; }

    public Task<OpenPageFollowSource?> GetOpenPageFollowAsync(
        Guid? sourcePageId, CancellationToken cancellationToken = default) =>
        Task.FromResult<OpenPageFollowSource?>(
            Open && sourcePageId is { } id ? new OpenPageFollowSource(id, "Page", AskName) : null);

    /// <summary>The source pages the list check was asked about, in order.</summary>
    public List<Guid?> ListSourcesAsked { get; } = [];

    /// <summary>Runs inside the list check, to model a change that lands after the first reads.</summary>
    public Func<Task>? DuringListCheck { get; set; }

    public async Task<bool> AllowsOpenListSignupAsync(
        Guid? sourcePageId, string listKey, CancellationToken cancellationToken = default)
    {
        ListSourcesAsked.Add(sourcePageId);
        if (DuringListCheck is { } hook) await hook();
        return Open && !(sourcePageId is { } id && ClosedSources.Contains(id));
    }

    public Task<bool> OffersListAsync(
        Guid? sourcePageId, string listKey, CancellationToken cancellationToken = default) =>
        Task.FromResult(Open);

    public Task<bool> OffersPageFollowAsync(Guid pageId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Open);

    public Task<bool> IsPublishedPageAsync(Guid pageId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Open);
}
