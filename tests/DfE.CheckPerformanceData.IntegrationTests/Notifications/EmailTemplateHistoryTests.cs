using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Migrations;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Restoring an archived template, the history of what happened to a template as a whole, and the
/// guard that stops an archived template being changed.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class EmailTemplateHistoryTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string Body = "Body [link]({{UnsubscribeUrl}})";

    private readonly List<Guid> _templateIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.EmailTemplateVersions.Where(v => _templateIds.Contains(v.EmailTemplateId)).ExecuteDeleteAsync();
        await ctx.EmailTemplates.Where(t => _templateIds.Contains(t.Id)).ExecuteDeleteAsync();
    }

    private static EmailTemplateService Sut(PortalDbContext ctx) => new(ctx);

    private async Task<Guid> CreateAsync(string name = "History me", string? description = null)
    {
        await using var ctx = fixture.CreateContext();
        var id = await Sut(ctx).CreateAsync(
            $"{name} {Guid.NewGuid():N}"[..Math.Min(name.Length + 9, 60)], description,
            EmailTemplateTriggers.PagePublished, "creator");
        _templateIds.Add(id);
        return id;
    }

    private async Task<List<EmailTemplateHistoryEntry>> HistoryAsync(Guid id)
    {
        await using var ctx = fixture.CreateContext();
        return [.. (await Sut(ctx).GetHistoryPageAsync(id, 1, 1000)).Items];
    }

    private async Task PublishVersionAsync(Guid id)
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.SaveDraftAsync(id, "S", Body, "admin");
        await sut.PublishDraftAsync(id, "admin");
    }

    [Fact]
    public async Task Create_WritesOneCreatedEvent_ByTheCreator()
    {
        var id = await CreateAsync();

        var history = await HistoryAsync(id);

        var entry = Assert.Single(history);
        Assert.Equal(EmailTemplateEventActions.Created, entry.Action);
        Assert.Equal("creator", entry.Actor);
    }

    [Fact]
    public async Task Restore_ClearsTheArchiveFields_LeavesTheVersions_AndWritesOneRestoredEvent()
    {
        var id = await CreateAsync();
        await PublishVersionAsync(id);
        await using (var ctx = fixture.CreateContext()) await Sut(ctx).ArchiveTemplateAsync(id, "archiver");

        await using var ctx2 = fixture.CreateContext();
        var outcome = await Sut(ctx2).RestoreTemplateAsync(id, "restorer");

        Assert.Equal(TemplateRestoreStatus.Restored, outcome.Status);
        await using var check = fixture.CreateContext();
        var template = await check.EmailTemplates.SingleAsync(t => t.Id == id);
        Assert.Null(template.ArchivedAtUtc);
        Assert.Null(template.ArchivedBy);
        Assert.Equal(1, await check.EmailTemplateVersions.CountAsync(v => v.EmailTemplateId == id));
        var restored = (await HistoryAsync(id)).Where(e => e.Action == EmailTemplateEventActions.Restored).ToList();
        Assert.Equal("restorer", Assert.Single(restored).Actor);
        Assert.NotNull(await Sut(check).GetDetailAsync(id));
    }

    [Fact]
    public async Task Restore_OfAnActiveTemplate_ChangesNothingAndWritesNoEvent()
    {
        var id = await CreateAsync();

        await using var ctx = fixture.CreateContext();
        var outcome = await Sut(ctx).RestoreTemplateAsync(id, "admin");

        Assert.Equal(TemplateRestoreStatus.AlreadyActive, outcome.Status);
        Assert.DoesNotContain(await HistoryAsync(id), e => e.Action == EmailTemplateEventActions.Restored);
    }

    [Fact]
    public async Task Restore_OfAnUnknownTemplate_IsNotFound()
    {
        await using var ctx = fixture.CreateContext();

        var outcome = await Sut(ctx).RestoreTemplateAsync(Guid.NewGuid(), "admin");

        Assert.Equal(TemplateRestoreStatus.NotFound, outcome.Status);
    }

    [Fact]
    public async Task Archive_WritesOneArchivedEvent()
    {
        var id = await CreateAsync();

        await using (var ctx = fixture.CreateContext()) await Sut(ctx).ArchiveTemplateAsync(id, "archiver");

        var archived = (await HistoryAsync(id)).Where(e => e.Action == EmailTemplateEventActions.Archived).ToList();
        Assert.Equal("archiver", Assert.Single(archived).Actor);
    }

    [Fact]
    public async Task RenameAndRedescribe_WriteOneEventEach_AndNothingWhenUnchanged()
    {
        var id = await CreateAsync("Old name", "old");
        string oldName;
        await using (var ctx = fixture.CreateContext())
            oldName = (await ctx.EmailTemplates.SingleAsync(t => t.Id == id)).Name;

        await using (var ctx = fixture.CreateContext())
            await Sut(ctx).UpdateDetailsAsync(id, "New name", "new", "editor");
        await using (var ctx = fixture.CreateContext())
            await Sut(ctx).UpdateDetailsAsync(id, "New name", "new", "editor");

        var history = await HistoryAsync(id);
        var name = Assert.Single(history, e => e.Action == EmailTemplateEventActions.NameChanged);
        Assert.Equal($"Name changed from '{oldName}' to 'New name'", name.Description);
        Assert.Single(history, e => e.Action == EmailTemplateEventActions.DescriptionChanged);
        Assert.Equal(3, history.Count);
    }

    [Fact]
    public async Task VersionActions_WriteEvents_ButDraftSavesDoNot()
    {
        var id = await CreateAsync();
        await using (var ctx = fixture.CreateContext())
        {
            var sut = Sut(ctx);
            await sut.SaveDraftAsync(id, "S", Body, "admin");
            await sut.SaveDraftAsync(id, "S2", Body, "admin");
        }
        Assert.Single(await HistoryAsync(id));

        await PublishVersionAsync(id);
        await using (var ctx = fixture.CreateContext())
        {
            var sut = Sut(ctx);
            await sut.SaveDraftAsync(id, "S3", Body, "admin");
            await sut.ScheduleVersionAsync(id, 2, DateTime.UtcNow.AddDays(2), null, "admin");
            await sut.CancelScheduleAsync(id, 2, "admin");
            await sut.DeleteVersionAsync(id, 2, "admin");
        }

        var texts = (await HistoryAsync(id)).Select(e => e.Description).ToList();
        Assert.Equal(
            ["Created", "Version 1 published", "Version 2 scheduled", "Version 2 unscheduled", "Version 2 deleted"],
            texts.AsEnumerable().Reverse());
    }

    [Fact]
    public async Task History_IsNewestFirst()
    {
        var id = await CreateAsync();
        await using (var ctx = fixture.CreateContext())
            await Sut(ctx).UpdateDetailsAsync(id, "Later name", null, "editor");

        var history = await HistoryAsync(id);

        Assert.Equal(EmailTemplateEventActions.NameChanged, history[0].Action);
        Assert.Equal(EmailTemplateEventActions.Created, history[^1].Action);
    }

    [Fact]
    public async Task Backfill_GivesExistingTemplatesACreatedEvent_AndAnArchivedEventWhenArchived()
    {
        var plain = Guid.NewGuid();
        var archived = Guid.NewGuid();
        var created = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var archivedAt = new DateTime(2026, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        await using (var ctx = fixture.CreateContext())
        {
            ctx.EmailTemplates.AddRange(
                new EmailTemplate
                {
                    Id = plain, Key = $"bf-{plain:N}"[..20], Name = "Plain",
                    CreatedAtUtc = created, CreatedBy = "maker", UpdatedAtUtc = created
                },
                new EmailTemplate
                {
                    Id = archived, Key = $"bf-{archived:N}"[..20], Name = "Archived",
                    CreatedAtUtc = created, CreatedBy = "maker", UpdatedAtUtc = created,
                    ArchivedAtUtc = archivedAt, ArchivedBy = "archiver"
                });
            await ctx.SaveChangesAsync();
        }
        _templateIds.AddRange([plain, archived]);

        await using (var ctx = fixture.CreateContext())
        {
            await ctx.Database.ExecuteSqlRawAsync(AddEmailTemplateEvents.BackfillSql);
            await ctx.Database.ExecuteSqlRawAsync(AddEmailTemplateEvents.BackfillSql);
        }

        var plainHistory = await HistoryAsync(plain);
        var entry = Assert.Single(plainHistory);
        Assert.Equal((EmailTemplateEventActions.Created, "maker", created), (entry.Action, entry.Actor, entry.OccurredAtUtc));
        var archivedHistory = await HistoryAsync(archived);
        Assert.Equal([EmailTemplateEventActions.Archived, EmailTemplateEventActions.Created],
            archivedHistory.Select(e => e.Action));
        Assert.Equal(archivedAt, archivedHistory[0].OccurredAtUtc);
    }

    [Fact]
    public async Task ArchivedTemplate_CanBeReadButNotChanged()
    {
        var id = await CreateAsync();
        await PublishVersionAsync(id);
        await using (var ctx = fixture.CreateContext())
        {
            await Sut(ctx).SaveDraftAsync(id, "Next", Body, "admin");
            await Sut(ctx).ArchiveTemplateAsync(id, "archiver");
        }

        await using var read = fixture.CreateContext();
        var sut = Sut(read);
        var detail = await sut.GetDetailAsync(id);
        Assert.NotNull(detail);
        Assert.True(detail.Summary.IsArchived);
        Assert.Equal("archiver", detail.Summary.ArchivedBy);
        Assert.Equal(2, (await sut.GetVersionsAsync(id)).Count);
        Assert.NotNull(await sut.GetVersionAsync(id, 1));
        Assert.NotNull(await sut.RenderVersionAsync(id, 1, new Dictionary<string, string?>()));

        // Every change is refused and leaves the rows as they were.
        Assert.False(await sut.UpdateDetailsAsync(id, "Renamed", null, "admin"));
        Assert.Null(await sut.GetOrCreateDraftAsync(id, "admin"));
        Assert.NotEqual(TemplateScheduleStatus.Scheduled,
            (await sut.ScheduleVersionAsync(id, 2, null, null, "admin")).Status);
        Assert.NotEqual(TemplateScheduleStatus.Scheduled,
            (await sut.CancelScheduleAsync(id, 1, "admin")).Status);
        Assert.NotEqual(TemplateVersionDeleteStatus.Deleted, (await sut.DeleteVersionAsync(id, 2, "admin")).Status);

        await using var check = fixture.CreateContext();
        var v2 = await check.EmailTemplateVersions.SingleAsync(v => v.EmailTemplateId == id && v.VersionId == 2);
        Assert.Null(v2.PublishFromUtc);
        Assert.Null(v2.DeletedAtUtc);
        Assert.Equal("Next", v2.Subject);
        Assert.Equal(TemplateArchiveStatus.NotFound, (await sut.CheckTemplateArchiveAsync(id)).Status);
    }
}
