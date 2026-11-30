using System.Text.Json.Nodes;
using DfE.CheckPerformanceData.Application.Common;
using DfE.CheckPerformanceData.Application.ContentPages;

namespace DfE.CheckPerformanceData.Application.PageTree;

// Applies a single editor action (an edit, or a save with no edit) to a PageNode's working draft
// version: loads the draft's content tree via IPageNodeService, mutates it through the pure
// ContentTreeEditor, re-anchors heading widgets, derives a plain-text body for FTS indexing, and
// autosaves via SaveWorkingContentAsync. That call updates the working draft. When the page has
// no draft, it adds one as a new version. Nothing is published here.
public sealed class PageNodeContentEditor(
    IPageNodeService pageNodes,
    IHtmlRenderingService htmlRenderer,
    IEnumerable<IWidgetPropsValidator>? validators = null) : IPageNodeContentEditor
{
    private readonly Dictionary<string, IWidgetPropsValidator> _validators =
        (validators ?? []).ToDictionary(v => v.WidgetType, StringComparer.Ordinal);

    public Task AddWidgetAsync(Guid nodeId, IReadOnlyList<TreeStep> path, string type, string? userId) =>
        MutateAsync(nodeId, userId, tree => ContentTreeEditor.InsertAt(tree, path, new WidgetNode
        {
            Type = type,
            Props = WidgetRegistry.CreateDefaultProps(type)
        }));

    public Task AddRegionAsync(Guid nodeId, IReadOnlyList<TreeStep> path, RegionLayout layout, string? userId) =>
        MutateAsync(nodeId, userId, tree => ContentTreeEditor.InsertAt(tree, path, new RegionNode
        {
            Layout = layout,
            Columns = EmptyColumns(layout)
        }));

    public Task MoveUpAsync(Guid nodeId, IReadOnlyList<TreeStep> path, string? userId) =>
        MutateAsync(nodeId, userId, tree => ContentTreeEditor.MoveUp(tree, path));

    public Task MoveDownAsync(Guid nodeId, IReadOnlyList<TreeStep> path, string? userId) =>
        MutateAsync(nodeId, userId, tree => ContentTreeEditor.MoveDown(tree, path));

    public Task DeleteAsync(Guid nodeId, IReadOnlyList<TreeStep> path, string? userId) =>
        MutateAsync(nodeId, userId, tree => ContentTreeEditor.Remove(tree, path));

    // The validator is chosen by the type of the widget already stored at the path, not by anything
    // the editor posted. Only this action validates: adding a widget saves its empty default props,
    // and a save, publish or import keeps the props it has.
    public async Task<WidgetPropsValidation> UpdateWidgetAsync(Guid nodeId, IReadOnlyList<TreeStep> path, JsonObject props, string? userId)
    {
        var json = await pageNodes.GetWorkingOrLatestContentAsync(nodeId) ?? "[]";
        var stored = ContentTreeEditor.NodeAt((ContentPageJson.Deserialize(json) ?? []).ToList(), path) as WidgetNode;
        var validator = stored is null ? null : _validators.GetValueOrDefault(stored.Type);

        var result = validator is null
            ? new WidgetPropsValidation(props, [])
            : await validator.ValidateAsync(props);
        if (!result.IsValid) return result;

        await MutateAsync(nodeId, userId, tree =>
        {
            if (ContentTreeEditor.NodeAt(tree, path) is WidgetNode widget)
                widget.Props = result.Props;
        });
        return result;
    }

    public Task MoveToAsync(Guid nodeId, IReadOnlyList<TreeStep> fromPath, IReadOnlyList<TreeStep> toPath, string? userId) =>
        MutateAsync(nodeId, userId, tree => ContentTreeEditor.MoveTo(tree, fromPath, toPath));

    // Persists the working draft without changing it. Routed through MutateAsync with a no-op edit
    // deliberately: the plain-text body and the heading anchors are derived there, and a save that
    // skipped that derivation would write an empty body over the page's search text.
    public Task SaveDraftAsync(Guid nodeId, string? userId) =>
        MutateAsync(nodeId, userId, _ => { });

    private async Task MutateAsync(Guid nodeId, string? userId, Action<List<ContentNode>> edit)
    {
        // Load draft if one exists, else the latest published version's content.
        // Avoids editing a blank document after a page has been published (no draft remains).
        var json = await pageNodes.GetWorkingOrLatestContentAsync(nodeId) ?? "[]";

        var tree = (ContentPageJson.Deserialize(json) ?? []).ToList();
        edit(tree);
        HeadingAnchorizer.Apply(tree);

        var newJson = ContentPageJson.Serialize(tree);
        var bodyPlainText = ContentPagePlainText.Extract(tree, htmlRenderer);

        await pageNodes.SaveWorkingContentAsync(nodeId, newJson, bodyPlainText, userId);
    }

    private static List<List<ContentNode>> EmptyColumns(RegionLayout layout) =>
        Enumerable.Range(0, RegionLayoutGrid.ColumnCount(layout))
            .Select(_ => new List<ContentNode>())
            .ToList();
}
