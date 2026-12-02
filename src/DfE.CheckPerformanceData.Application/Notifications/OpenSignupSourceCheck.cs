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
    public async Task<bool> AllowsOpenListSignupAsync(
        Guid? sourcePageId, string listKey, CancellationToken cancellationToken = default)
    {
        if (sourcePageId is not { } pageId || pageId == Guid.Empty || string.IsNullOrWhiteSpace(listKey))
            return false;

        var node = await pageNodes.GetNodeByIdAsync(pageId);
        if (node is null || node.DeletedDate is not null || node.PageType != "content")
            return false;

        var live = await pageNodes.GetLivePageAsync(node.Path, timeProvider.GetUtcNow().UtcDateTime);
        if (live is null || live.Node.Id != pageId)
            return false;

        try
        {
            var tree = ContentPageJson.Deserialize(live.Version.Content);
            if (tree is null) return false;

            var key = listKey.Trim();
            return ContentTreeWalker.AllWidgets(tree).Any(w =>
                w.Type == "subscribe"
                && SubscribeModes.Parse(w.GetString("mode")) == SubscribeMode.List
                && string.Equals(w.GetString("listKey")?.Trim(), key, StringComparison.OrdinalIgnoreCase)
                && !SubscribeWidgetSettings.RequiresSignIn(w));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or NotSupportedException)
        {
            // Content that cannot be read cannot show that the page allows it.
            return false;
        }
    }
}
