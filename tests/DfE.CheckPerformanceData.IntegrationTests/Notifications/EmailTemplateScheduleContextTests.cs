using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

// What the schedule page needs that is not on the version itself: the clock's instant, whether a
// scheduled version can still be cancelled, and whether ending the live version leaves nothing in
// use. The service answers these so the controller holds no clock and no resolver.
[Collection(nameof(PostgresCollection))]
public sealed class EmailTemplateScheduleContextTests(PostgresFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2031, 5, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly Guid _templateId = Guid.NewGuid();
    private const string Words = " {{UnsubscribeUrl}}";

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        ctx.EmailTemplates.Add(new EmailTemplate
        {
            Id = _templateId, Key = $"sched-{_templateId:N}"[..30], Name = "Schedule",
            CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.EmailTemplateVersions.Where(v => v.EmailTemplateId == _templateId).ExecuteDeleteAsync();
        await ctx.EmailTemplates.Where(t => t.Id == _templateId).ExecuteDeleteAsync();
    }

    private EmailTemplateService Sut(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) =>
        new(ctx, notifySettings: null, new SteppableTimeProvider(Start));

    private async Task<EmailTemplateVersionDto> PublishV1Async(EmailTemplateService sut)
    {
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V1", "one" + Words, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");
        return (await sut.GetVersionsAsync(_templateId)).Single(v => v.VersionId == 1);
    }

    [Fact]
    public async Task GetNowUtc_IsTheServicesClock()
    {
        await using var ctx = fixture.CreateContext();
        Assert.Equal(Start.UtcDateTime, Sut(ctx).GetNowUtc());
    }

    [Fact]
    public async Task LiveVersionWithAnEndAndNoSuccessor_GetsTheWarning_AndCannotBeCancelled()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var v1 = await PublishV1Async(sut);

        var context = await sut.GetScheduleContextAsync(_templateId, v1, Start.UtcDateTime.AddDays(3));

        Assert.Equal(Start.UtcDateTime, context.NowUtc);
        Assert.False(context.CanCancel);
        Assert.Contains("No other version will be used", context.NoSuccessorWarning);
    }

    [Fact]
    public async Task LiveVersionWithNoProposedEnd_HasNoWarning()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var v1 = await PublishV1Async(sut);

        var context = await sut.GetScheduleContextAsync(_templateId, v1, proposedEndUtc: null);

        Assert.Null(context.NoSuccessorWarning);
    }

    [Fact]
    public async Task LiveVersionWhoseEndIsFollowedByAScheduledVersion_HasNoWarning()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var v1 = await PublishV1Async(sut);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V2", "two" + Words, "admin");
        var end = Start.UtcDateTime.AddDays(3);
        await sut.ScheduleVersionAsync(_templateId, 2, end, null, "admin");

        var context = await sut.GetScheduleContextAsync(_templateId, v1, end);

        Assert.Null(context.NoSuccessorWarning);
    }

    [Fact]
    public async Task ScheduledVersionStartingInTheFuture_CanBeCancelled_AndGetsNoWarning()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await PublishV1Async(sut);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V2", "two" + Words, "admin");
        await sut.ScheduleVersionAsync(_templateId, 2, Start.UtcDateTime.AddDays(1), null, "admin");
        var v2 = (await sut.GetVersionsAsync(_templateId)).Single(v => v.VersionId == 2);

        var context = await sut.GetScheduleContextAsync(_templateId, v2, v2.PublishToUtc);

        Assert.True(context.CanCancel);
        Assert.Null(context.NoSuccessorWarning);
    }
}
