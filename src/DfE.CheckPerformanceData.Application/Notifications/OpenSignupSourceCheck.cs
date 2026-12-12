using System.Text.Json;
using DfE.CheckPerformanceData.Application.ContentPages;
using DfE.CheckPerformanceData.Application.PageTree;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Reads the published version of the page that sent the visitor, never a draft. A draft can hold
/// an unticked widget that no editor has published. The page id comes from the request, so it is
/// only a lookup key: the published content decides.
/// </summary>
public sealed class OpenSignupSourceCheck(IPageNodeService pageNodes, TimeProvider timeProvider) : IOpenSignupSourceCheck
{
    public Task<bool> AllowsOpenListSignupAsync(
        Guid? sourcePageId, string listKey, CancellationToken cancellationToken = default) =>
        HasListWidgetAsync(sourcePageId, listKey, w => !SubscribeWidgetSettings.RequiresSignIn(w));

    public Task<bool> OffersListAsync(
        Guid? sourcePageId, string listKey, CancellationToken cancellationToken = default) =>
        HasListWidgetAsync(sourcePageId, listKey, _ => true);

    // True when the published page has a list-mode widget for the key that also passes the filter.
    private async Task<bool> HasListWidgetAsync(Guid? sourcePageId, string listKey, Func<WidgetNode, bool> filter)
    {
        if (string.IsNullOrWhiteSpace(listKey)) return false;

        var key = listKey.Trim();
        return await ReadPublishedWidgetsAsync(sourcePageId, (_, widgets) => widgets.Any(w =>
            SubscribeModes.Parse(w.GetString("mode")) == SubscribeMode.List
            && string.Equals(w.GetString("listKey")?.Trim(), key, StringComparison.OrdinalIgnoreCase)
            && filter(w)));
    }

    public Task<OpenPageFollowSource?> GetOpenPageFollowAsync(
        Guid? sourcePageId, CancellationToken cancellationToken = default) =>
        ReadPublishedWidgetsAsync(sourcePageId, (node, widgets) =>
        {
            var open = widgets
                .Where(w => SubscribeModes.Parse(w.GetString("mode")) == SubscribeMode.Page
                            && !SubscribeWidgetSettings.RequiresSignIn(w))
                .ToList();

            return open.Count == 0
                ? null
                : new OpenPageFollowSource(node.Id, node.Title, open.Any(SubscribeWidgetSettings.AsksName));
        });

    public async Task<bool> IsPublishedPageAsync(Guid pageId, CancellationToken cancellationToken = default)
    {
        if (pageId == Guid.Empty) return false;

        var node = await pageNodes.GetNodeByIdAsync(pageId);
        if (node is null || node.DeletedDate is not null) return false;

        var live = await pageNodes.GetLivePageAsync(node.Path, timeProvider.GetUtcNow().UtcDateTime);
        return live is not null && live.Node.Id == pageId;
    }

    // Applies a decision to the Email sign-up widgets on the live version of a content page. A page
    // that is missing, deleted, not a content page or not published gives the default (a refusal),
    // and so does content that cannot be read: the decision runs inside the catch, because reading
    // a prop of the wrong kind throws.
    private async Task<T?> ReadPublishedWidgetsAsync<T>(
        Guid? sourcePageId, Func<PageNodeDto, IReadOnlyList<WidgetNode>, T?> decide)
    {
        if (sourcePageId is not { } pageId || pageId == Guid.Empty) return default;

        var node = await pageNodes.GetNodeByIdAsync(pageId);
        if (node is null || node.DeletedDate is not null || node.PageType != "content") return default;

        var live = await pageNodes.GetLivePageAsync(node.Path, timeProvider.GetUtcNow().UtcDateTime);
        if (live is null || live.Node.Id != pageId) return default;

        try
        {
            var tree = ContentPageJson.Deserialize(live.Version.Content);
            if (tree is null) return default;

            var widgets = ContentTreeWalker.AllWidgets(tree).Where(w => w.Type == "subscribe").ToList();
            return decide(live.Node, widgets);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or NotSupportedException)
        {
            // Content that cannot be read cannot show that the page allows it.
            return default;
        }
    }
}
