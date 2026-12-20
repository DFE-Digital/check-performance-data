using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The one concurrency property version deletion depends on: a delete and an enqueue of the same
/// version can never both succeed. Every other deletion rule (live, scheduled, already used, audit,
/// soft-delete) is pinned alongside the rest of the service's behaviour in
/// <see cref="EmailTemplateServiceTests"/>; this file is only for the row-lock interaction, which
/// needs two real connections to prove deterministically.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class EmailTemplateVersionDeletionTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _templateId = Guid.NewGuid();
    private const string UnsubscribeSuffix = " {{UnsubscribeUrl}}";

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        ctx.EmailTemplates.Add(new EmailTemplate
        {
            Id = _templateId, Key = $"del-{_templateId:N}"[..30], Name = "Deletion test",
            CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var sendIds = await ctx.NotificationSends
            .Where(s => s.EmailTemplateVersionId != null &&
                        ctx.EmailTemplateVersions.Any(v => v.EmailTemplateId == _templateId && v.Id == s.EmailTemplateVersionId))
            .Select(s => s.Id).ToListAsync();
        await ctx.NotificationSends.Where(s => sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.EmailTemplateVersions.Where(v => v.EmailTemplateId == _templateId).ExecuteDeleteAsync();
        await ctx.EmailTemplates.Where(t => t.Id == _templateId).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task ADeleteAndAnEnqueueOfTheSameVersion_NeverBothSucceed()
    {
        await using var setupCtx = fixture.CreateContext();
        var sut = new EmailTemplateService(setupCtx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "S", "B" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        var version = await setupCtx.EmailTemplateVersions.SingleAsync(v => v.EmailTemplateId == _templateId);

        // Ends its window so the version is not live — isolating this test's proof (the row lock)
        // from the separate, already-covered "a live version cannot be deleted" refusal.
        await TemplateWindowTestHelper.EndWindowAsync(sut, _templateId, version.VersionId, version.PublishFromUtc);

        // A plain ADO.NET connection holds the lock: EF's own retrying execution strategy refuses a
        // user-managed transaction, so this goes around it, the same way the codebase's other
        // deliberate-lock-contention tests do (see SuppressionServiceTests).
        await using var lockConnection = new Npgsql.NpgsqlConnection(fixture.ConnectionString);
        await lockConnection.OpenAsync();
        await using var lockTx = await lockConnection.BeginTransactionAsync();

        // The exact lock PagePublishNotifier takes on the version it is about to enqueue against,
        // before writing the send row.
        await using (var lockCommand = new Npgsql.NpgsqlCommand(
            "SELECT 1 FROM email_template_versions WHERE id = @id AND deleted_at_utc IS NULL FOR SHARE",
            lockConnection, lockTx))
        {
            lockCommand.Parameters.AddWithValue("id", version.Id);
            await using var reader = await lockCommand.ExecuteReaderAsync();
        }

        var deleteTask = Task.Run(async () =>
        {
            await using var ctxB = fixture.CreateContext();
            return await new EmailTemplateService(ctxB).DeleteVersionAsync(_templateId, version.VersionId, "admin");
        });

        // The delete's own FOR UPDATE lock on the same row must block behind the held FOR SHARE
        // lock: this is what makes the ordering deterministic rather than a timing race.
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        Assert.False(deleteTask.IsCompleted);

        var sendId = Guid.NewGuid();
        await using (var insertCommand = new Npgsql.NpgsqlCommand(
            """
            INSERT INTO notification_sends (id, kind, subject, email_template_version_id, created_at_utc, recipient_count)
            VALUES (@id, 'PageChanged', 's', @versionRowId, now(), 1)
            """,
            lockConnection, lockTx))
        {
            insertCommand.Parameters.AddWithValue("id", sendId);
            insertCommand.Parameters.AddWithValue("versionRowId", version.Id);
            await insertCommand.ExecuteNonQueryAsync();
        }
        await lockTx.CommitAsync();

        var outcome = await deleteTask;

        Assert.Equal(TemplateVersionDeleteStatus.Refused, outcome.Status);
        Assert.Equal(TemplateVersionDeleteBlock.UsedBySends, outcome.Block);
        Assert.Equal(1, outcome.SendCount);

        // A fresh context: setupCtx still tracks the row it loaded before the delete, so reading it
        // again through that context would answer from memory and pass whatever the delete did.
        await using var verifyCtx = fixture.CreateContext();
        var reloaded = await verifyCtx.EmailTemplateVersions.AsNoTracking().SingleAsync(v => v.Id == version.Id);
        Assert.Null(reloaded.DeletedAtUtc);
    }
}
