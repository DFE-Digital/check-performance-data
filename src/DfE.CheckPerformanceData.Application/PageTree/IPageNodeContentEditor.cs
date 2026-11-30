using System.Text.Json.Nodes;
using DfE.CheckPerformanceData.Application.ContentPages;

namespace DfE.CheckPerformanceData.Application.PageTree;

// Draft widget-tree mutation operations for a PageNode's working version. Keyed by node Guid,
// mirrors IContentPageEditor but loads/saves via IPageNodeService rather than IContentPageRepository.
// No version is created here — that happens only when the page is published.
public interface IPageNodeContentEditor
{
    Task AddWidgetAsync(Guid nodeId, IReadOnlyList<TreeStep> path, string type, string? userId);

    Task AddRegionAsync(Guid nodeId, IReadOnlyList<TreeStep> path, RegionLayout layout, string? userId);

    Task MoveUpAsync(Guid nodeId, IReadOnlyList<TreeStep> path, string? userId);

    Task MoveDownAsync(Guid nodeId, IReadOnlyList<TreeStep> path, string? userId);

    Task DeleteAsync(Guid nodeId, IReadOnlyList<TreeStep> path, string? userId);

    // Checks the props with the validator for the stored widget's type, if it has one. When the check
    // finds errors, nothing is saved and the result holds them.
    Task<WidgetPropsValidation> UpdateWidgetAsync(Guid nodeId, IReadOnlyList<TreeStep> path, JsonObject props, string? userId);

    Task MoveToAsync(Guid nodeId, IReadOnlyList<TreeStep> fromPath, IReadOnlyList<TreeStep> toPath, string? userId);

    /// <summary>
    /// Persists the working draft unchanged, re-deriving the plain-text search body and heading
    /// anchors. Used by the editor's Save button, which changes no widget.
    /// </summary>
    Task SaveDraftAsync(Guid nodeId, string? userId);
}
