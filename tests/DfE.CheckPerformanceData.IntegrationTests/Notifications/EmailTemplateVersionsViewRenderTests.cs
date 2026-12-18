using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Web.Models.EmailTemplates;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Renders the version history through the real Razor view engine to pin that every action sits in
/// one column and that a version which cannot be deleted says why.
/// </summary>
public sealed class EmailTemplateVersionsViewRenderTests
{
    private const string ViewPath = "/Views/EmailTemplatesAdmin/Versions.cshtml";

    private static EmailTemplateVersionDto Version(
        int id,
        bool isLive = false,
        DateTime? from = null,
        bool canDelete = false,
        TemplateVersionDeleteBlock? block = null,
        int sends = 0) => new()
        {
            Id = Guid.NewGuid(),
            VersionId = id,
            IsLive = isLive,
            PublishFromUtc = from,
            Subject = "S",
            Body = "B",
            MinorVersion = 0,
            CreatedAtUtc = new DateTime(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc),
            CanDelete = canDelete,
            DeleteBlockedBy = block,
            SendCount = sends
        };

    private static Task<string> RenderAsync(bool canManage, params EmailTemplateVersionDto[] versions) =>
        RazorPartialRenderer.RenderAsync(ViewPath, new EmailTemplateVersionsViewModel
        {
            NowUtc = DateTime.UtcNow, Id = Guid.NewGuid(),
            Name = "Page published",
            Versions = OnePage(versions),
            HighestVersionId = Highest(versions),
            CanManageDates = canManage
        });

    private static AdminListPage<T> OnePage<T>(params T[] items) => new(items, items.Length, 1, 20);

    private static int Highest(EmailTemplateVersionDto[] versions) =>
        versions.Length == 0 ? 0 : versions.Max(v => v.VersionId);

    [Fact]
    public async Task Actions_AreOneColumn_NotSeparateColumns()
    {
        var html = await RenderAsync(true, Version(1, isLive: true, from: new DateTime(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc)));

        Assert.Contains(">Actions</th>", html);
        Assert.Contains("govuk-list", html);
        Assert.Equal(7, System.Text.RegularExpressions.Regex.Matches(html, "<th ").Count);
        Assert.DoesNotContain("<span class=\"govuk-visually-hidden\">Preview</span></th>", html);
        Assert.Contains("In use from", html);
        Assert.DoesNotContain("Saved by</th>", html);
        Assert.Contains("Last saved", html);
    }

    [Fact]
    public async Task LiveVersion_SaysItCannotBeDeleted()
    {
        var html = await RenderAsync(true,
            Version(1, isLive: true, from: new DateTime(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc), block: TemplateVersionDeleteBlock.IsLive));

        Assert.Contains("In use, cannot be deleted", html);
        Assert.DoesNotContain("/delete\"", html);
    }

    [Fact]
    public async Task ScheduledVersion_SaysItCannotBeDeleted()
    {
        var html = await RenderAsync(true,
            Version(2, from: DateTime.UtcNow.AddDays(5), block: TemplateVersionDeleteBlock.IsScheduled));

        Assert.Contains("Scheduled, cannot be deleted", html);
        Assert.DoesNotContain("/delete\"", html);
    }

    [Fact]
    public async Task UsedVersion_SaysHowManyEmails()
    {
        var html = await RenderAsync(true,
            Version(1, from: new DateTime(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc), block: TemplateVersionDeleteBlock.UsedBySends, sends: 3));

        Assert.Contains("Used for 3 emails, cannot be deleted", html);
    }

    [Fact]
    public async Task UsedVersion_SingleEmail_IsNotPlural()
    {
        var html = await RenderAsync(true,
            Version(1, from: new DateTime(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc), block: TemplateVersionDeleteBlock.UsedBySends, sends: 1));

        Assert.Contains("Used for 1 email, cannot be deleted", html);
    }

    [Fact]
    public async Task DeletableVersion_OffersDeleteAndNoReason()
    {
        var html = await RenderAsync(true,
            Version(1, from: new DateTime(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc), canDelete: true));

        Assert.Contains("/versions/1/delete\"", html);
        Assert.DoesNotContain("cannot be deleted", html);
        Assert.Contains("Delete<span class=\"govuk-visually-hidden\"> version 1</span>", html);
    }

    [Fact]
    public async Task WithoutManageRights_NoScheduleDeleteOrReason()
    {
        var html = await RenderAsync(false, Version(1, isLive: true, from: DateTime.UtcNow.AddDays(-1), block: TemplateVersionDeleteBlock.IsLive));

        Assert.Contains("Preview<span class=\"govuk-visually-hidden\"> version 1</span>", html);
        Assert.DoesNotContain("cannot be deleted", html);
        Assert.DoesNotContain("/schedule", html);
    }

    // ── Archived templates and the template history ───────────────────────────

    private static Task<string> RenderModelAsync(EmailTemplateVersionsViewModel model) =>
        RazorPartialRenderer.RenderAsync(ViewPath, model);

    private static EmailTemplateVersionsViewModel ArchivedModel(params EmailTemplateVersionDto[] versions) => new()
    {
        NowUtc = DateTime.UtcNow, Id = Guid.NewGuid(),
        Name = "Page published",
        Versions = OnePage(versions),
        HighestVersionId = Highest(versions),
        CanManageDates = true,
        ArchivedAtUtc = new DateTime(2026, 12, 3, 14, 0, 0, DateTimeKind.Utc),
        ArchivedBy = "someone"
    };

    [Fact]
    public async Task ArchivedTemplate_ShowsTheNotice_AndOnlyPreviewLinks()
    {
        var html = await RenderModelAsync(ArchivedModel(
            Version(2, from: null), Version(1, isLive: true, from: new DateTime(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc), canDelete: true)));

        Assert.Contains("This template was archived on 3 Dec 2026 UTC by An administrator. Restore it to make changes.", html);
        Assert.Contains("/versions/1/preview", html);
        Assert.Contains("/versions/2/preview", html);
        Assert.DoesNotContain("/schedule", html);
        Assert.DoesNotContain("/delete", html);
        Assert.DoesNotContain(">Edit<", html);
        Assert.DoesNotContain("Change dates", html);
    }

    [Fact]
    public async Task ActiveTemplate_ShowsNoArchivedNotice()
    {
        var html = await RenderAsync(true, Version(1, isLive: true, from: new DateTime(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc)));

        Assert.DoesNotContain("This template was archived", html);
    }

    [Fact]
    public async Task TemplateHistory_IsATableOfDateWhatHappenedAndBy_InTheOrderGiven()
    {
        var model = new EmailTemplateVersionsViewModel
        {
            NowUtc = DateTime.UtcNow,
            Id = Guid.NewGuid(),
            Name = "Page published",
            Versions = OnePage(Version(1)),
            CanManageDates = true,
            History = OnePage<EmailTemplateHistoryEntry>(
            [
                new EmailTemplateHistoryEntry
                {
                    OccurredAtUtc = new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc), Actor = "x",
                    Action = EmailTemplateEventActions.Restored
                },
                new EmailTemplateHistoryEntry
                {
                    OccurredAtUtc = new DateTime(2026, 12, 3, 9, 0, 0, DateTimeKind.Utc), Actor = "system",
                    Action = EmailTemplateEventActions.NameChanged, Detail = "from 'A' to 'B'"
                },
                new EmailTemplateHistoryEntry
                {
                    OccurredAtUtc = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc), Actor = null,
                    Action = EmailTemplateEventActions.Created
                }
            ])
        };

        var html = await RenderModelAsync(model);

        Assert.Contains("<h2 class=\"govuk-heading-m\">Template history</h2>", html);
        Assert.Contains(">Date</th>", html);
        Assert.Contains(">What happened</th>", html);
        Assert.Contains(">By</th>", html);
        Assert.Contains("Name changed from &#x27;A&#x27; to &#x27;B&#x27;", html);
        var restored = html.IndexOf("Restored", StringComparison.Ordinal);
        var renamed = html.IndexOf("Name changed", StringComparison.Ordinal);
        var created = html.LastIndexOf(">Created<", StringComparison.Ordinal);
        Assert.True(restored > 0 && restored < renamed && renamed < created);
    }

    [Fact]
    public async Task TemplateHistory_WithNoEntries_SaysSo()
    {
        var html = await RenderAsync(true, Version(1));

        Assert.Contains("Template history", html);
        Assert.Contains("No history recorded.", html);
    }

    // Both tables are paged. Each pager has its own name, and its links keep the other table's page.
    [Fact]
    public async Task TwoPagers_EachKeepTheOtherTablesPage_AndHaveTheirOwnName()
    {
        var id = Guid.NewGuid();
        var history = Enumerable.Range(0, 20).Select(i => new EmailTemplateHistoryEntry
        {
            OccurredAtUtc = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc), Action = EmailTemplateEventActions.Created
        }).ToArray();
        var model = new EmailTemplateVersionsViewModel
        {
            NowUtc = DateTime.UtcNow, Id = id, Name = "Page published",
            Versions = new AdminListPage<EmailTemplateVersionDto>([Version(21)], 41, 2, 20),
            HighestVersionId = 41,
            History = new AdminListPage<EmailTemplateHistoryEntry>(history, 45, 3, 20)
        };

        var html = await RenderModelAsync(model);

        Assert.Contains("aria-label=\"Versions pagination\"", html);
        Assert.Contains("aria-label=\"Template history pagination\"", html);
        Assert.Contains($"/admin/notifications/templates/{id}/versions?versionsPage=3&amp;historyPage=3", html);
        Assert.Contains($"/admin/notifications/templates/{id}/versions?versionsPage=2&amp;historyPage=2", html);
    }
}
