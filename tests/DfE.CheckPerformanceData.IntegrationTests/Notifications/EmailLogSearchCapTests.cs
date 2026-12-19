using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// A search reads the log once and counts its matches only up to a cap, and the reconciler's
/// lookups by message id and client reference have indexes. Rows are stamped far in the future so
/// they sort first whatever else is in the shared table.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class EmailLogSearchCapTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset Future = new(2198, 6, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly EmailLogTestClock _clock = new(Future);
    private readonly string _recipient = $"cap-{Guid.NewGuid():N}@example.test";
    private ServiceProvider _provider = null!;

    public Task InitializeAsync()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => fixture.CreateContext());
        services.AddScoped<IPortalDbContext>(sp => sp.GetRequiredService<PortalDbContext>());
        _provider = services.BuildServiceProvider();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.EmailLogEntries.Where(e => e.Recipient == _recipient).ExecuteDeleteAsync();
        await _provider.DisposeAsync();
    }

    private EmailLog Sut(int cap = EmailLog.DefaultSearchMatchCap) => new(
        _provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<EmailLog>.Instance, _clock)
    {
        SearchMatchCap = cap
    };

    private async Task RecordAsync(string subject, int minute)
    {
        _clock.Now = Future.AddMinutes(minute);
        await Sut().RecordAsync(new EmailLogRecord(
            EmailLogSource.Module, "Generic", _recipient, subject, "template-1",
            new Dictionary<string, object?> { ["subject"] = subject }, "client-ref", null,
            EmailLogOutcome.Sent, null, "msg-1"));
    }

    [Fact]
    public async Task Search_UnderTheCap_CountsEveryMatch_AndIsNotCapped()
    {
        var token = "cq" + Guid.NewGuid().ToString("N")[..10];
        for (var i = 1; i <= 3; i++) await RecordAsync($"{token} {i}", i);

        var page = await Sut(cap: 3).ListAsync(1, 2, null, token);

        Assert.Equal(3, page.Total);
        Assert.False(page.TotalIsCapped);
        Assert.Equal([$"{token} 3", $"{token} 2"], page.Entries.Select(e => e.Subject));
    }

    [Fact]
    public async Task Search_OverTheCap_CountsToTheCap_SaysSo_AndPagesTheNewestMatches()
    {
        var token = "cq" + Guid.NewGuid().ToString("N")[..10];
        for (var i = 1; i <= 5; i++) await RecordAsync($"{token} {i}", i);

        var page1 = await Sut(cap: 3).ListAsync(1, 2, null, token);
        var page2 = await Sut(cap: 3).ListAsync(2, 2, null, token);
        var page3 = await Sut(cap: 3).ListAsync(3, 2, null, token);

        Assert.Equal(3, page1.Total);
        Assert.True(page1.TotalIsCapped);
        Assert.Equal([$"{token} 5", $"{token} 4"], page1.Entries.Select(e => e.Subject));
        Assert.Equal([$"{token} 3"], page2.Entries.Select(e => e.Subject));
        Assert.Empty(page3.Entries);
    }

    [Fact]
    public async Task List_WithoutASearch_IsNeverCapped()
    {
        var page = await Sut(cap: 1).ListAsync(1, 1, null, null);

        Assert.False(page.TotalIsCapped);
    }

    // With sequential scans off, the planner uses an index when one can serve the statement. A plan
    // that still scans the table means no index fits the lookup: the reconciler's two updates, and
    // the outbox claim's oldest-first order over waiting and in-progress rows.
    [Theory]
    [InlineData("UPDATE email_log_entries SET delivery_status = 'delivered' WHERE notify_message_id = 'm-1' AND delivery_status IS NULL",
        "ix_email_log_entries_notify_message_id")]
    [InlineData("UPDATE email_log_entries SET delivery_status = 'unknown' WHERE client_reference = 'r-1' AND outcome = 'Sent'",
        "ix_email_log_entries_client_reference")]
    [InlineData("SELECT id FROM notification_send_recipients WHERE status IN ('Pending', 'Sending') ORDER BY created_at_utc LIMIT 50",
        "ix_notification_send_recipients_in_flight_created_at")]
    public async Task Lookups_UseAnIndex(string statement, string index)
    {
        Assert.Contains(index, await PlanAsync(fixture, statement));
    }

    // The reconciler's claim reads unreconciled sends never-checked first, then by due time and
    // age. The index must give that order itself, so the claim reads only the rows it takes.
    [Fact]
    public async Task ReconcileClaim_ReadsTheDueIndexInOrder_WithoutASort()
    {
        var plan = await PlanAsync(fixture, """
            SELECT id FROM notification_sends
            WHERE delivery_reconciled_at_utc IS NULL
              AND (delivery_next_check_at_utc IS NULL OR delivery_next_check_at_utc <= now())
            ORDER BY delivery_next_check_at_utc NULLS FIRST, created_at_utc
            LIMIT 50
            """);

        Assert.Contains("ix_notification_sends_delivery_due", plan);
        Assert.DoesNotContain("Sort", plan);
    }

    internal static async Task<string> PlanAsync(PostgresFixture fixture, string statement)
    {
        await using var ctx = fixture.CreateContext();
        await ctx.Database.OpenConnectionAsync();
        // Sequential scans and sorts are switched off, so the plan shows a scan or a sort only
        // when no index can serve the statement. Without this, the choice between two usable
        // indexes depends on the row counts other tests leave in the shared database.
        await ctx.Database.ExecuteSqlRawAsync("SET enable_seqscan = off");
        await ctx.Database.ExecuteSqlRawAsync("SET enable_sort = off");
        await using var command = ctx.Database.GetDbConnection().CreateCommand();
        command.CommandText = $"EXPLAIN {statement}";
        var lines = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) lines.Add(reader.GetString(0));
        return string.Join("\n", lines);
    }
}
