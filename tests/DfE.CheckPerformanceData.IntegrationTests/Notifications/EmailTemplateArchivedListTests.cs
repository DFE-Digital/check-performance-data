using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>The template list filter: active (the default), archived, or both.</summary>
[Collection(nameof(PostgresCollection))]
public sealed class EmailTemplateArchivedListTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _activeId = Guid.NewGuid();
    private readonly Guid _archivedId = Guid.NewGuid();
    private readonly DateTime _archivedAt = new(2026, 11, 30, 9, 15, 0, DateTimeKind.Utc);

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        ctx.EmailTemplates.Add(New(_activeId, "Still active"));
        var archived = New(_archivedId, "Put away");
        archived.ArchivedAtUtc = _archivedAt;
        archived.ArchivedBy = "admin-3";
        ctx.EmailTemplates.Add(archived);
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.EmailTemplates.Where(t => t.Id == _activeId || t.Id == _archivedId).ExecuteDeleteAsync();
    }

    private static EmailTemplate New(Guid id, string name) => new()
    {
        Id = id, Key = $"list-{id:N}"[..30], Name = name,
        CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
    };

    private async Task<IReadOnlyList<EmailTemplateSummary>> ListAsync(TemplateListFilter filter)
    {
        await using var ctx = fixture.CreateContext();
        var all = await new EmailTemplateService(ctx).GetListAsync(filter, 1, 10_000);
        return all.Items.Where(t => t.Id == _activeId || t.Id == _archivedId).ToList();
    }

    [Fact]
    public async Task Active_ListsOnlyTemplatesThatAreNotArchived()
    {
        var rows = await ListAsync(TemplateListFilter.Active);

        var row = Assert.Single(rows);
        Assert.Equal(_activeId, row.Id);
        Assert.False(row.IsArchived);
    }

    [Fact]
    public async Task Archived_ListsOnlyArchivedTemplates_WithWhenAndBy()
    {
        var rows = await ListAsync(TemplateListFilter.Archived);

        var row = Assert.Single(rows);
        Assert.Equal(_archivedId, row.Id);
        Assert.True(row.IsArchived);
        Assert.Equal(_archivedAt, row.ArchivedAtUtc);
        Assert.Equal("admin-3", row.ArchivedBy);
    }

    [Fact]
    public async Task All_ListsBoth()
    {
        var rows = await ListAsync(TemplateListFilter.All);

        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => r.Id == _activeId && !r.IsArchived);
        Assert.Contains(rows, r => r.Id == _archivedId && r.IsArchived);
    }

    [Fact]
    public async Task GetAllAsync_StaysActiveOnly_SoPickersNeverOfferAnArchivedTemplate()
    {
        await using var ctx = fixture.CreateContext();

        var all = await new EmailTemplateService(ctx).GetAllAsync();

        Assert.Contains(all, t => t.Id == _activeId);
        Assert.DoesNotContain(all, t => t.Id == _archivedId);
    }
}
