namespace DfE.CheckPerformanceData.Application.PageTree;

// Orchestrates page-tree operations: path computation on create, version seeding, working-draft
// resolution, publish scheduling, and soft-delete with children guard.
public sealed class PageNodeService(IPageNodeRepository repository) : IPageNodeService
{
    // Empty content for a brand-new "content" page — matches ContentPageService.EmptyTree ("[]").
    private const string EmptyContentTree = "[]";

    public async Task<PageNodeDto> CreatePageAsync(
        Guid? parentId, string segment, string title, string pageType, string? userId)
    {
        var path = await ComputePathAsync(parentId, segment);
        var node = await repository.CreateNodeAsync(parentId, segment, path, title, pageType, userId);

        if (pageType is "content" or "wiki")
        {
            var emptyContent = pageType == "content" ? EmptyContentTree : string.Empty;
            await repository.AddVersionAsync(node.Id, emptyContent, string.Empty, null, null, userId);
        }

        return node;
    }

    public Task<PageNodeDto?> GetNodeByIdAsync(Guid id) =>
        repository.GetByIdAsync(id);

    public Task<List<PageNodeTreeItemDto>> GetTreeAsync() =>
        repository.GetTreeAsync();

    public Task<PageNodeDto?> GetNodeByPathAsync(string path) =>
        repository.GetByPathAsync(path);

    public async Task<LivePageResult?> GetLivePageAsync(string path, DateTime nowUtc)
    {
        var node = await repository.GetByPathAsync(path);
        if (node is null) return null;

        var version = await repository.GetLiveVersionAsync(node.Id, nowUtc);
        if (version is null) return null;

        return new LivePageResult { Node = node, Version = version };
    }

    public async Task SaveWorkingContentAsync(
        Guid nodeId, string content, string bodyPlainText, string? userId)
    {
        var versions = await repository.GetVersionsAsync(nodeId);

        var working = WorkingDraft(versions);

        if (working is not null)
            await repository.UpdateVersionContentAsync(nodeId, working.VersionId, content, bodyPlainText, userId);
        else
            await repository.AddVersionAsync(nodeId, content, bodyPlainText, null, null, userId);
    }

    // The working draft is the highest-VersionId version with no publish window that no newer
    // version replaced. GetVersionsAsync returns versions ordered descending by VersionId.
    private static PageNodeVersionDto? WorkingDraft(IEnumerable<PageNodeVersionDto> versions) =>
        versions.FirstOrDefault(v => v.PublishFrom is null && !v.IsSuperseded);

    public async Task PublishAsync(Guid nodeId, int versionId, DateTime? from, DateTime? to, string? userId)
    {
        await repository.ExecuteInTransactionAsync(async () =>
        {
            await repository.UpdateVersionWindowAsync(nodeId, versionId, from, to, userId);
            await repository.RecomputeCurrentAsync(nodeId, DateTime.UtcNow);
        });
    }

    public Task<List<PageNodeVersionDto>> GetVersionsAsync(Guid nodeId) =>
        repository.GetVersionsAsync(nodeId);

    public async Task<string?> GetWorkingOrLatestContentAsync(Guid nodeId)
    {
        var versions = await GetVersionsAsync(nodeId);
        var draft = WorkingDraft(versions);
        if (draft is not null)
            return draft.Content;
        // No draft: return the latest published version's content (first in desc-ordered list).
        return versions.FirstOrDefault()?.Content;
    }

    public async Task DeleteAsync(Guid nodeId, string? userId)
    {
        if (await repository.HasChildrenAsync(nodeId))
            throw new InvalidOperationException(
                $"Cannot delete page node {nodeId}: it still has child nodes. " +
                "Delete or reparent the children first.");

        await repository.SoftDeleteAsync(nodeId, userId);
    }

    public Task<List<PageNodeDto>> GetDeletedAsync() => repository.GetDeletedAsync();

    public Task SetShowInMenuAsync(Guid nodeId, bool showInMenu, string? userId) =>
        repository.SetShowInMenuAsync(nodeId, showInMenu, userId);

    public Task SetAppearInSearchAsync(Guid nodeId, bool appearInSearch, string? userId) =>
        repository.SetAppearInSearchAsync(nodeId, appearInSearch, userId);

    public Task SetKeywordsAsync(Guid nodeId, string? keywords, string? userId) =>
        repository.SetKeywordsAsync(nodeId, keywords, userId);

    public Task RestoreAsync(Guid nodeId, string? userId) => repository.RestoreAsync(nodeId, userId);

    public async Task<MoveNodeResult> MoveNodeAsync(
        Guid nodeId, Guid? newParentId, int newSortOrder, string? userId)
    {
        var node = await repository.GetByIdAsync(nodeId);
        if (node is null) return MoveNodeResult.NotFound;

        PageNodeDto? newParent = null;
        if (newParentId.HasValue)
        {
            newParent = await repository.GetByIdAsync(newParentId.Value);
            if (newParent is null) return MoveNodeResult.NotFound;

            // Prevent a cycle: newParent must not be the node itself or any descendant.
            if (newParent.Id == node.Id
                || newParent.Path == node.Path
                || newParent.Path.StartsWith(node.Path + "/", StringComparison.Ordinal))
                return MoveNodeResult.Cycle;
        }

        // Path = parent.Path + "/" + segment, or just segment when moving to root.
        var newPath = newParent is null ? node.Segment : $"{newParent.Path}/{node.Segment}";

        // Path collision: another live node already occupies this URL.
        if (!string.Equals(newPath, node.Path, StringComparison.Ordinal))
        {
            var existing = await repository.GetByPathAsync(newPath);
            if (existing is not null && existing.Id != node.Id)
                return MoveNodeResult.PathConflict;
        }

        // Reorder siblings at both the old and new parents so SortOrder values are dense and
        // the moved node lands at the requested position. This makes the tree stable regardless
        // of what the existing SortOrder values were before.
        var tree = await repository.GetTreeAsync();
        var newSiblings = tree
            .Where(n => n.ParentId == newParentId && n.Id != node.Id)
            .OrderBy(n => n.SortOrder)
            .ThenBy(n => n.CreatedDate)
            .Select(n => n.Id)
            .ToList();

        var insertAt = Math.Clamp(newSortOrder, 0, newSiblings.Count);
        var newOrder = new List<(Guid Id, int SortOrder)>();
        for (var i = 0; i < newSiblings.Count; i++)
        {
            var pos = i < insertAt ? i : i + 1;
            newOrder.Add((newSiblings[i], pos));
        }
        newOrder.Add((node.Id, insertAt));

        List<(Guid Id, int SortOrder)>? oldOrder = null;
        if (node.ParentId != newParentId)
        {
            var oldSiblings = tree
                .Where(n => n.ParentId == node.ParentId && n.Id != node.Id)
                .OrderBy(n => n.SortOrder)
                .ThenBy(n => n.CreatedDate)
                .Select(n => n.Id)
                .ToList();
            oldOrder = oldSiblings.Select((id, i) => (id, i)).ToList();
        }

        await repository.ExecuteInTransactionAsync(async () =>
        {
            await repository.MoveNodeAsync(node.Id, newParentId, newPath, insertAt, userId);
            // Reassign SortOrder on siblings that weren't the moved node so their ordering
            // is contiguous and matches the visible tree.
            var moveAssignments = newOrder.Where(x => x.Id != node.Id).ToList();
            if (moveAssignments.Count > 0)
                await repository.SetSiblingOrderAsync(moveAssignments);
            if (oldOrder is not null && oldOrder.Count > 0)
                await repository.SetSiblingOrderAsync(oldOrder);
        });

        return MoveNodeResult.Ok;
    }

    public async Task MoveAsync(Guid nodeId, string direction)
    {
        var node = await repository.GetByIdAsync(nodeId);
        if (node is null) return; // node does not exist; caller should have validated

        var all = await repository.GetTreeAsync();

        // Use (SortOrder, CreatedDate) as the visible order so equal-SortOrder siblings
        // (common in seeded/legacy data where everything was 0) are still reorderable.
        var siblings = all
            .Where(n => n.ParentId == node.ParentId)
            .OrderBy(n => n.SortOrder)
            .ThenBy(n => n.CreatedDate)
            .ToList();

        var idx = siblings.FindIndex(n => n.Id == nodeId);
        if (idx < 0) return; // unexpected: node not in tree

        var targetIdx = direction == "up" ? idx - 1 : idx + 1;

        // Already at the end in that direction → no-op.
        if (targetIdx < 0 || targetIdx >= siblings.Count) return;

        // Reorder the sibling list then assign zero-based SortOrders to all siblings so
        // the operation is idempotent and robust even when current SortOrders are all equal.
        var item = siblings[idx];
        siblings.RemoveAt(idx);
        siblings.Insert(targetIdx, item);

        var orders = siblings
            .Select((s, i) => (s.Id, SortOrder: i))
            .ToList();

        await repository.SetSiblingOrderAsync(orders);
    }

    public async Task<int?> GetPublishTargetVersionAsync(Guid nodeId)
    {
        var versions = await GetVersionsAsync(nodeId);
        return PublishTarget(versions)?.VersionId;
    }

    // The version "publish draft" makes live: the working draft, else the latest version, which
    // covers a page whose only versions are scheduled or expired.
    private static PageNodeVersionDto? PublishTarget(IReadOnlyList<PageNodeVersionDto> versions) =>
        WorkingDraft(versions) ?? versions.FirstOrDefault();


    public async Task<Guid?> PublishDraftAsync(Guid nodeId, string? userId)
    {
        var versions = await GetVersionsAsync(nodeId);
        // "Publish draft" publishes the version currently being edited live now. That version is the
        // working draft (highest-VersionId with no window) if one exists, otherwise the latest version
        // — which covers pages whose only version is scheduled or expired (no null-window draft).
        // GetVersionsAsync returns versions ordered descending by VersionId, so FirstOrDefault = latest.
        var target = PublishTarget(versions);
        if (target is null) return null; // no versions (e.g. a folder node)
        await PublishAsync(nodeId, target.VersionId, DateTime.UtcNow, null, userId);
        return target.Id;
    }

    public async Task UnpublishAsync(Guid nodeId, string? userId)
    {
        var versions = await GetVersionsAsync(nodeId);
        var live = versions.FirstOrDefault(v => v.IsCurrent);
        if (live is null) return;
        // Clear the publish window — the version becomes an unscheduled draft again.
        await PublishAsync(nodeId, live.VersionId, null, null, userId);
    }

    public async Task<bool> IsPublishedAsync(Guid nodeId)
    {
        var versions = await GetVersionsAsync(nodeId);
        return versions.Any(v => v.IsCurrent);
    }

    public async Task<RenameNodeResult> RenameNodeAsync(
        Guid id, string newSegment, string newTitle, string? newSubtitle, string? newPageName, string? userId)
    {
        // Capitals are put right without a word; anything else that breaks the rule is refused.
        newSegment = PageSegment.Normalise(newSegment);
        newTitle ??= string.Empty;

        if (!PageSegment.IsValid(newSegment))
            return RenameNodeResult.InvalidSegment;

        var node = await repository.GetByIdAsync(id);
        if (node is null) return RenameNodeResult.NotFound;

        var newPath = await ComputePathAsync(node.ParentId, newSegment);

        // No-op path change: title/subtitle/pageName only. Still allow the write so those persist.
        if (!string.Equals(newPath, node.Path, StringComparison.Ordinal))
        {
            var occupant = await repository.GetByPathAsync(newPath);
            if (occupant is not null && occupant.Id != id)
                return RenameNodeResult.PathConflict;
        }

        // Treat empty subtitle / pageName as "clear" so an editor can remove either.
        var subtitle = string.IsNullOrWhiteSpace(newSubtitle) ? null : newSubtitle;
        var pageName = string.IsNullOrWhiteSpace(newPageName) ? null : newPageName;

        await repository.RenameNodeAndCascadeAsync(id, newSegment, newPath, newTitle, subtitle, pageName, userId);
        return RenameNodeResult.Ok;
    }

    public async Task<PageNodeDto?> CopyPageAsync(Guid sourceId, string? userId)
    {
        var source = await repository.GetByIdAsync(sourceId);
        if (source is null) return null;

        // Find an available <segment>-copy / -copy-2 / -copy-3 slot under the source's parent.
        // Reasoning-wise we could keep bumping forever, but bounding at 100 stops a runaway loop
        // if some other bug makes GetByPathAsync always return something (never expected in
        // practice — an editor can only ever create a bounded number of copies).
        for (var i = 1; i <= 100; i++)
        {
            var suffix = i == 1 ? "-copy" : $"-copy-{i}";
            var candidateSegment = source.Segment + suffix;
            var candidatePath = await ComputePathAsync(source.ParentId, candidateSegment);
            var occupant = await repository.GetByPathAsync(candidatePath);
            if (occupant is not null) continue;

            var candidateTitle = i == 1 ? $"{source.Title} - Copy" : $"{source.Title} - Copy ({i})";
            return await repository.CopyNodeAsync(sourceId, candidateSegment, candidateTitle, userId);
        }

        // 100 copies of the same page and none of them free? Something has gone very wrong.
        throw new InvalidOperationException(
            $"Could not find a free -copy segment slot under parent {source.ParentId} for page {sourceId}.");
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private async Task<string> ComputePathAsync(Guid? parentId, string segment)
    {
        if (parentId is null)
            return segment;

        var parent = await repository.GetByIdAsync(parentId.Value)
            ?? throw new InvalidOperationException(
                $"Parent page node {parentId} not found.");

        return parent.Path + "/" + segment;
    }
}
