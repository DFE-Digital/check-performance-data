using System.Text.Json;
using DfE.CheckPerformanceData.Application.ContentPages;
using DfE.CheckPerformanceData.Application.PageTree;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Reads the published version of the page that sent the visitor, never a draft. A draft can hold
/// an unticked widget that no editor has published. The page id comes from the request, so it is
/// only a lookup key: the published content decides.
///
/// Every sign-up asks the same question through <see cref="Offers"/>: does the published page have
/// an Email sign-up widget for this target, and may this audience use it? A signed-in visitor may
/// use any such widget. Somebody who is not signed in may use only one with "Only people signed in
/// with DfE Sign-in can sign up" unticked.
/// </summary>
public sealed class OpenSignupSourceCheck(IPageNodeService pageNodes, TimeProvider timeProvider) : IOpenSignupSourceCheck
{
    private enum Audience { SignedIn, Anyone }

    public Task<bool> AllowsOpenListSignupAsync(
        Guid? sourcePageId, string listKey, CancellationToken cancellationToken = default) =>
        OffersListToAsync(sourcePageId, listKey, Audience.Anyone);

    public Task<bool> OffersListAsync(
        Guid? sourcePageId, string listKey, CancellationToken cancellationToken = default) =>
        OffersListToAsync(sourcePageId, listKey, Audience.SignedIn);

    public Task<OpenPageFollowSource?> GetOpenPageFollowAsync(
        Guid? sourcePageId, CancellationToken cancellationToken = default) =>
        PageFollowForAsync(sourcePageId, Audience.Anyone);

    public async Task<bool> OffersPageFollowAsync(Guid pageId, CancellationToken cancellationToken = default) =>
        await PageFollowForAsync(pageId, Audience.SignedIn) is not null;

    private async Task<bool> OffersListToAsync(Guid? sourcePageId, string listKey, Audience audience)
    {
        if (string.IsNullOrWhiteSpace(listKey)) return false;

        var key = listKey.Trim();
        return await ReadPublishedWidgetsAsync(sourcePageId, (_, widgets) => widgets.Any(w =>
            Offers(w, SubscribeMode.List, audience)
            && string.Equals(w.GetString("listKey")?.Trim(), key, StringComparison.OrdinalIgnoreCase)));
    }

    private Task<OpenPageFollowSource?> PageFollowForAsync(Guid? pageId, Audience audience) =>
        ReadPublishedWidgetsAsync(pageId, (node, widgets) =>
        {
            var offering = widgets.Where(w => Offers(w, SubscribeMode.Page, audience)).ToList();

            return offering.Count == 0
                ? null
                : new OpenPageFollowSource(node.Id, node.Title, offering.Any(SubscribeWidgetSettings.AsksName));
        });

    // The one rule: a widget in the right mode, and a sign-in setting this audience passes.
    private static bool Offers(WidgetNode widget, SubscribeMode mode, Audience audience) =>
        SubscribeModes.Parse(widget.GetString("mode")) == mode
        && (audience == Audience.SignedIn || !SubscribeWidgetSettings.RequiresSignIn(widget));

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
