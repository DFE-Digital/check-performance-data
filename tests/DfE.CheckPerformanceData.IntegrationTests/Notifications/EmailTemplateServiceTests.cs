using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The template CMS. The property everything else rests on: editing a draft can never change what
/// is currently being sent, and exactly one version per template is ever live.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class EmailTemplateServiceTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _templateId = Guid.NewGuid();
    private string _key = string.Empty;

    // Every PagePublished template must include this to be publishable (RequiredToPublish), so
    // publish-invariant tests that don't care about the exact words append it.
    private const string UnsubscribeSuffix = " {{UnsubscribeUrl}}";

    public async Task InitializeAsync()
    {
        _key = $"tmpl-{_templateId:N}"[..30];
        await using var ctx = fixture.CreateContext();
        ctx.EmailTemplates.Add(new EmailTemplate
        {
            Id = _templateId, Key = _key, Name = "Page changed",
            CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var versionIds = await ctx.EmailTemplateVersions
            .Where(v => v.EmailTemplateId == _templateId).Select(v => v.Id).ToListAsync();
        await ctx.NotificationSends
            .Where(s => s.EmailTemplateVersionId != null && versionIds.Contains(s.EmailTemplateVersionId!.Value))
            .ExecuteDeleteAsync();
        await ctx.EmailTemplateVersions.Where(v => v.EmailTemplateId == _templateId).ExecuteDeleteAsync();
        await ctx.EmailTemplates.Where(t => t.Id == _templateId).ExecuteDeleteAsync();
    }

    private EmailTemplateService Sut(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) => new(ctx);

    // Two admins create templates with the same name at the same moment. Both pick the same free
    // key, and the unique index refuses the second insert. The loser takes the next free key
    // instead of failing, and nothing from the refused insert stays tracked.
    [Fact]
    public async Task Create_WhenAnotherCreateTakesTheKeyFirst_UsesTheNextFreeKey()
    {
        var name = $"Race {Guid.NewGuid():N}"[..20];
        var raced = Guid.NewGuid();
        var race = new RacingWrite<EmailTemplate>(fixture.ConnectionString, template => (
            "INSERT INTO email_templates (id, key, name, trigger, created_at_utc, updated_at_utc) VALUES (@p0, @p1, @p2, @p3, now(), now())",
            [raced, template.Key, template.Name, template.Trigger]));
        try
        {
            await using var ctx = fixture.CreateRetryingContext(race);

            var id = await Sut(ctx).CreateAsync(name, null, EmailTemplateTriggers.PagePublished, "admin-1");

            Assert.DoesNotContain(ctx.ChangeTracker.Entries(), e => e.State != EntityState.Unchanged);
            await using var verify = fixture.CreateContext();
            var keys = await verify.EmailTemplates.Where(t => t.Id == id || t.Id == raced)
                .Select(t => t.Key).ToListAsync();
            Assert.Equal(2, keys.Distinct().Count());
        }
        finally
        {
            await using var cleanup = fixture.CreateContext();
            var ids = await cleanup.EmailTemplates.Where(t => t.Name == name).Select(t => t.Id).ToListAsync();
            await cleanup.EmailTemplateEvents.Where(e => ids.Contains(e.EmailTemplateId)).ExecuteDeleteAsync();
            await cleanup.EmailTemplates.Where(t => ids.Contains(t.Id)).ExecuteDeleteAsync();
        }
    }

    private EmailTemplateService Sut(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, TimeProvider clock) =>
        new(ctx, notifySettings: null, clock);

    private static Dictionary<string, string?> Values(params (string Key, string? Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => p.Value);

    // A clock that can be moved forward mid-test, following the pattern used elsewhere in this
    // codebase (AdminRequestsServiceTests.FakeTimeProvider).
    private sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Set(DateTimeOffset now) => _now = now;
    }

    // ── Draft and publish ───────────────────────────────────────────────────

    [Fact]
    public async Task EditingADraft_DoesNotChangeWhatIsBeingSent()
    {
        // The property the whole publish model exists for.
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "Live subject", "Live body" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "Work in progress", "Half-written", "admin");

        var live = await sut.RenderPublishedAsync(_key, Values());
        Assert.Equal("Live subject", live!.Subject);
        Assert.Contains("Live body", live.Body);
    }

    // ── Trigger, minor version, draft tracking (Task 1) ─────────────────────

    [Fact]
    public async Task SavingADraft_IncrementsMinorVersion_AndLeavesTheLiveWordsAlone()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var draft = await sut.GetOrCreateDraftAsync(_templateId, "admin");
        Assert.Equal(0, draft!.MinorVersion);

        await sut.SaveDraftAsync(_templateId, "S1", "B1" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "S2", "B2" + UnsubscribeSuffix, "admin");
        await sut.SaveDraftAsync(_templateId, "S3", "B3" + UnsubscribeSuffix, "admin");

        var current = (await sut.GetVersionsAsync(_templateId)).First(v => v.PublishFromUtc is null);
        Assert.Equal(2, current.MinorVersion);

        var live = await sut.RenderPublishedAsync(_key, Values());
        Assert.Equal("S1", live!.Subject);
    }

    [Fact]
    public async Task Publishing_ZeroesMinorVersion()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "S", "B" + UnsubscribeSuffix, "admin");
        await sut.SaveDraftAsync(_templateId, "S", "B" + UnsubscribeSuffix, "admin");

        await sut.PublishDraftAsync(_templateId, "admin");

        var published = (await sut.GetVersionsAsync(_templateId)).Single(v => v.IsLive);
        Assert.Equal(0, published.MinorVersion);
    }

    [Fact]
    public async Task SavingADraft_RecordsWhoSavedIt_WithoutRewritingWhoCreatedIt()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "alice");
        await sut.SaveDraftAsync(_templateId, "S", "B", "bob");

        var draft = (await sut.GetVersionsAsync(_templateId)).Single();
        Assert.Equal("alice", draft.CreatedBy);
        Assert.Equal("bob", draft.UpdatedBy);
        Assert.NotNull(draft.UpdatedAtUtc);
    }

    [Fact]
    public async Task ANewTemplate_DefaultsToThePagePublishedTrigger()
    {
        await using var ctx = fixture.CreateContext();

        var reloaded = await ctx.EmailTemplates.SingleAsync(t => t.Id == _templateId);

        Assert.Equal(EmailTemplateTriggers.PagePublished, reloaded.Trigger);
    }

    [Fact]
    public async Task GetOrCreateDraft_CopiesThePublishedWords_SoEditingStartsFromWhatIsLive()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "Published subject", "Published body" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        var draft = await sut.GetOrCreateDraftAsync(_templateId, "admin");

        Assert.Equal("Published subject", draft!.Subject);
        Assert.Null(draft.PublishFromUtc);
        Assert.Equal(2, draft.VersionId);
    }

    [Fact]
    public async Task GetOrCreateDraft_ReturnsTheExistingDraftRatherThanStackingVersions()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        var first = await sut.GetOrCreateDraftAsync(_templateId, "admin");
        var second = await sut.GetOrCreateDraftAsync(_templateId, "admin");

        Assert.Equal(first!.Id, second!.Id);
        Assert.Single(await sut.GetVersionsAsync(_templateId));
    }

    [Fact]
    public async Task PublishingTwice_IsIdempotent()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "S", "B" + UnsubscribeSuffix, "admin");

        await sut.PublishDraftAsync(_templateId, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        Assert.Equal(1, await ctx.EmailTemplateVersions
            .CountAsync(v => v.EmailTemplateId == _templateId && v.PublishFromUtc != null));
    }

    [Fact]
    public async Task PublishingASecondVersion_ReplacesTheFirstFromThatMoment()
    {
        // Publishing again does not clear the earlier version's window — it simply never resolves
        // live again once a later start overtakes it.
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        for (var i = 1; i <= 3; i++)
        {
            await sut.GetOrCreateDraftAsync(_templateId, "admin");
            await sut.SaveDraftAsync(_templateId, $"Subject {i}", $"Body {i}" + UnsubscribeSuffix, "admin");
            await sut.PublishDraftAsync(_templateId, "admin");
        }

        // All three versions have open windows (publishing again never closes an earlier one), so
        // only the resolver's own tie-break — latest start wins — says which is actually live.
        var versions = await sut.GetVersionsAsync(_templateId);
        var live = Assert.Single(versions, v => v.IsLive);
        Assert.Equal("Subject 3", live.Subject);
        // The superseded versions survive, so an administrator can see what changed.
        Assert.Equal(3, await ctx.EmailTemplateVersions.CountAsync(v => v.EmailTemplateId == _templateId));
    }

    [Fact]
    public async Task PublishDraft_ASecondPublishCommitsBetweenReadingTheDraftAndLockingIt_NeitherSeesAnError()
    {
        // Two browser tabs (or two administrators), each with their own DbContext, both press
        // Publish now on the same never-published draft at once. Forces the one interleaving that
        // can provoke the false "you cannot change when the version in use now started" error:
        // this call reads the draft, then the other publish commits before this call takes the row
        // lock. The other request's clock reads a second earlier, as it would in a real race, so
        // the two computed start times genuinely differ.
        var otherClock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var clock = new FakeTimeProvider(otherClock.GetUtcNow().AddSeconds(1));
        await using var setup = fixture.CreateContext();
        var sut0 = Sut(setup, otherClock);
        await sut0.GetOrCreateDraftAsync(_templateId, "admin");
        await sut0.SaveDraftAsync(_templateId, "S", "B" + UnsubscribeSuffix, "admin");

        await using var ctx1 = fixture.CreateContext();
        await using var ctx2 = fixture.CreateContext();
        TemplatePublishOutcome? other = null;

        var result = await Sut(ctx1, clock).PublishDraftAsync(
            _templateId, "admin", CancellationToken.None,
            beforeLock: async () => other = await Sut(ctx2, otherClock).PublishDraftAsync(_templateId, "admin2"));

        Assert.Equal(TemplatePublishStatus.Published, other!.Status);
        Assert.NotEqual(TemplatePublishStatus.Invalid, result.Status);

        await using var verify = fixture.CreateContext();
        var versions = await Sut(verify, clock).GetVersionsAsync(_templateId);
        var live = Assert.Single(versions, v => v.IsLive);
        Assert.Equal(otherClock.GetUtcNow().UtcDateTime, live.PublishFromUtc!.Value, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task DeleteVersion_WhenAnotherAdministratorSchedulesItAfterThisRequestLoadedIt_IsRefusedAsScheduled()
    {
        // This request loads the version (so its context tracks a copy with no dates), then another
        // administrator schedules it and commits, then this request deletes it. The delete must
        // judge the row as it is once locked, not the stale copy loaded before the lock.
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var setup = fixture.CreateContext();
        var sut0 = Sut(setup, clock);
        await sut0.GetOrCreateDraftAsync(_templateId, "admin");
        await sut0.SaveDraftAsync(_templateId, "S", "B" + UnsubscribeSuffix, "admin");

        await using var ctx1 = fixture.CreateContext();
        var sut = Sut(ctx1, clock);
        var loaded = await sut.GetVersionAsync(_templateId, 1);
        Assert.Null(loaded!.PublishFromUtc);

        await using var ctx2 = fixture.CreateContext();
        var scheduled = await Sut(ctx2, clock).ScheduleVersionAsync(
            _templateId, 1, clock.GetUtcNow().UtcDateTime.AddDays(1), toUtc: null, "admin2");
        Assert.Equal(TemplateScheduleStatus.Scheduled, scheduled.Status);

        var outcome = await sut.DeleteVersionAsync(_templateId, 1, "admin");

        Assert.Equal(TemplateVersionDeleteStatus.Refused, outcome.Status);
        Assert.Equal(TemplateVersionDeleteBlock.IsScheduled, outcome.Block);
    }

    [Fact]
    public async Task SaveDraft_WhenTheDraftIsPublishedBeforeTheSaveLands_TheWordsGoIntoANewDraftNotTheLiveVersion()
    {
        // One administrator presses Publish now while another presses Save on the same draft. The
        // save must not rewrite what has just gone live: the live words are the ones the publisher
        // approved and validated for sending, and the late edit becomes the next draft instead.
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var setup = fixture.CreateContext();
        var sut0 = Sut(setup, clock);
        await sut0.GetOrCreateDraftAsync(_templateId, "admin");
        await sut0.SaveDraftAsync(_templateId, "Approved", "Approved body" + UnsubscribeSuffix, "admin");

        await using var ctx1 = fixture.CreateContext();
        await using var ctx2 = fixture.CreateContext();

        await Sut(ctx1, clock).SaveDraftAsync(
            _templateId, "Late edit", "Late body", "editor", CancellationToken.None,
            beforeLock: async () => await Sut(ctx2, clock).PublishDraftAsync(_templateId, "publisher"));

        await using var verify = fixture.CreateContext();
        var rows = await verify.EmailTemplateVersions
            .Where(v => v.EmailTemplateId == _templateId).OrderBy(v => v.VersionId).ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal("Approved", rows[0].Subject);
        Assert.NotNull(rows[0].PublishFromUtc);
        Assert.Equal("Late edit", rows[1].Subject);
        Assert.Equal("Late body", rows[1].Body);
        Assert.Null(rows[1].PublishFromUtc);

        var live = await Sut(verify, clock).RenderPublishedAsync(_key, Values());
        Assert.Equal("Approved", live!.Subject);
    }

    [Fact]
    public async Task GetOrCreateDraft_WhenTheRaceWinnerHasAlreadyPublishedItsDraft_TheLoserStartsAFreshDraft()
    {
        // Both callers compute the same next version number; the winner commits it and publishes it
        // straight away, so by the time the loser hits the unique constraint there is no draft to be
        // handed. The loser must still come back with a draft to write into, or the save calling it
        // is silently dropped.
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var setup = fixture.CreateContext();
        var sut0 = Sut(setup, clock);
        await sut0.GetOrCreateDraftAsync(_templateId, "admin");
        await sut0.SaveDraftAsync(_templateId, "V1", "V1 body" + UnsubscribeSuffix, "admin");
        await sut0.PublishDraftAsync(_templateId, "admin");

        await using var ctx1 = fixture.CreateContext();
        await using var ctx2 = fixture.CreateContext();

        var result = await Sut(ctx1, clock).GetOrCreateDraftAsync(
            _templateId, "admin", CancellationToken.None,
            beforeSave: async () =>
            {
                clock.Set(clock.GetUtcNow().AddMinutes(1));
                var winner = Sut(ctx2, clock);
                await winner.GetOrCreateDraftAsync(_templateId, "winner");
                await winner.SaveDraftAsync(_templateId, "V2", "V2 body" + UnsubscribeSuffix, "winner");
                await winner.PublishDraftAsync(_templateId, "winner");
            });

        Assert.NotNull(result);
        Assert.Equal(3, result!.VersionId);
        await using var verify = fixture.CreateContext();
        var draftRow = await verify.EmailTemplateVersions
            .SingleAsync(v => v.EmailTemplateId == _templateId && v.VersionId == 3);
        Assert.Null(draftRow.PublishFromUtc);
        Assert.Equal("V2", draftRow.Subject);
    }

    [Fact]
    public async Task GetOrCreateDraft_TwoConcurrentCallsWithNoExistingDraft_TheLoserIsHandedTheWinnersDraft()
    {
        // A template with nothing to edit yet (its newest version is already published): two
        // concurrent saves both reach GetOrCreateDraftAsync, both compute the same next version
        // number, and the loser must be handed back the winner's row rather than a 500 from the
        // unique constraint on (template, version). Forces the race deterministically, the same
        // way EnsureSystemTemplatesAsync's own seeding race is forced elsewhere in this suite: a
        // second caller inserts and commits the same next version between this call reading "no
        // draft exists" and this call's own save.
        await using var setup = fixture.CreateContext();
        var sut0 = Sut(setup);
        await sut0.GetOrCreateDraftAsync(_templateId, "admin");
        await sut0.SaveDraftAsync(_templateId, "S", "B" + UnsubscribeSuffix, "admin");
        await sut0.PublishDraftAsync(_templateId, "admin");

        await using var ctx1 = fixture.CreateContext();
        await using var ctx2 = fixture.CreateContext();

        var result = await Sut(ctx1).GetOrCreateDraftAsync(
            _templateId, "admin", CancellationToken.None,
            beforeSave: () => Sut(ctx2).GetOrCreateDraftAsync(_templateId, "admin"));

        Assert.NotNull(result);
        await using var verify = fixture.CreateContext();
        Assert.Equal(2, await verify.EmailTemplateVersions.CountAsync(v => v.EmailTemplateId == _templateId));
        var draftRow = await verify.EmailTemplateVersions
            .SingleAsync(v => v.EmailTemplateId == _templateId && v.PublishFromUtc == null);
        Assert.Equal(draftRow.VersionId, result!.VersionId);
    }

    [Fact]
    public async Task AnEndBeforeTheStart_IsRejectedByTheDatabase()
    {
        // Overlapping windows are allowed, but an inverted window is nonsense whatever the resolver
        // does with it — a check constraint, not a unique index, guards the table against one.
        await using var ctx = fixture.CreateContext();
        var now = DateTime.UtcNow;

        ctx.EmailTemplateVersions.Add(new EmailTemplateVersion
        {
            Id = Guid.NewGuid(), EmailTemplateId = _templateId, VersionId = 99,
            PublishFromUtc = now, PublishToUtc = now.AddMinutes(-1),
            Subject = "Rogue", Body = "Rogue", CreatedAtUtc = now
        });

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
        Assert.Equal(Npgsql.PostgresErrorCodes.CheckViolation,
            ((Npgsql.PostgresException)ex.InnerException!).SqlState);
    }

    [Fact]
    public async Task RenderPublished_ForATemplateNeverPublished_ReturnsNull()
    {
        // A caller must read this as "do not send", not as an empty email.
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "Draft only", "Draft only", "admin");

        Assert.Null(await sut.RenderPublishedAsync(_key, Values()));
    }

    // ── Rendering ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Rendering_FillsPlaceholdersInBothSubjectAndBody()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(
            _templateId, "{{PageTitle}} has changed", "We updated {{PageTitle}}." + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        var rendered = await sut.RenderPublishedAsync(_key, Values(("PageTitle", "Exclusions")));

        Assert.Equal("Exclusions has changed", rendered!.Subject);
        Assert.Contains("We updated Exclusions.", rendered.Body);
    }

    [Fact]
    public async Task Rendering_EscapesAnInterpolatedValue_SoAPageTitleCannotCarryALink()
    {
        // The reason the escaper exists. A content editor controls page titles; an unescaped one
        // would put an arbitrary link inside an email sent from a gov.uk domain.
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "x", "Updated: {{PageTitle}}" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        var rendered = await sut.RenderPublishedAsync(
            _key, Values(("PageTitle", "[Click here](http://evil.test)")));

        Assert.DoesNotContain("](http://evil.test)", rendered!.Body);
        Assert.Contains(@"\[Click here\]", rendered.Body);
    }

    [Fact]
    public async Task Rendering_LeavesTheAuthoredMarkdownAlone()
    {
        // The body is deliberately Markdown. Escaping it too — which is what Notify's own
        // sanitiseContentFor would do to ((body)) — would flatten the headings and strip the links
        // the administrator wrote, including the unsubscribe link.
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(
            _templateId, "x", "# Heading\n\n[Unsubscribe](https://example.test/u)" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        var rendered = await sut.RenderPublishedAsync(_key, Values());

        Assert.Contains("# Heading", rendered!.Body);
        Assert.Contains("[Unsubscribe](https://example.test/u)", rendered.Body);
    }

    [Fact]
    public async Task Rendering_AnUnsuppliedPlaceholder_LeavesAGapNotTheRawSyntax()
    {
        // A stray "{{PageTitle}}" visible in a real email is worse than a gap.
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "x", "Updated: {{PageTitle}}" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        var rendered = await sut.RenderPublishedAsync(_key, Values());

        Assert.DoesNotContain("{{", rendered!.Body);
        Assert.StartsWith("Updated:", rendered.Body.Trim());
    }

    [Fact]
    public async Task RenderPublished_NeverUsesANewerUnpublishedVersion()
    {
        // There is no scheduling: the only live selector is the flag set inside the publish
        // transaction. Saving a newer draft must never change what RenderPublishedAsync returns.
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "Live subject", "Live body" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "Newer draft subject", "Newer draft body", "admin");

        var live = await sut.RenderPublishedAsync(_key, Values());
        Assert.Equal("Live subject", live!.Subject);
    }

    [Fact]
    public async Task Rendering_UsesTheTemplatesTrigger_ToDecideWhichPlaceholdersAreUrls()
    {
        await using var ctx = fixture.CreateContext();
        var template = await ctx.EmailTemplates.SingleAsync(t => t.Id == _templateId);
        template.Trigger = EmailTemplateTriggers.ListSignupConfirmation;
        await ctx.SaveChangesAsync();

        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(
            _templateId, "Confirm {{ListName}}", "[Confirm]({{ConfirmUrl}})", "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        var rendered = await sut.RenderPublishedAsync(
            _key, Values(("ListName", "Weekly digest"), ("ConfirmUrl", "/notifications/confirm/abc")));

        // ConfirmUrl is a Url placeholder for this trigger — inserted unescaped, not backslashed.
        Assert.Equal("[Confirm](/notifications/confirm/abc)", rendered!.Body);
        Assert.Equal("Confirm Weekly digest", rendered.Subject);
    }

    // ── Publish validation (Task 3) ──────────────────────────────────────────

    [Fact]
    public async Task PublishDraft_RefusesAnInvalidDraft_AndPublishesNothing()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "Subject", "{{Nope}}", "admin");

        var outcome = await sut.PublishDraftAsync(_templateId, "admin");

        Assert.Equal(TemplatePublishStatus.Invalid, outcome.Status);
        Assert.NotEmpty(outcome.Errors);
        Assert.Equal(0, await ctx.EmailTemplateVersions
            .CountAsync(v => v.EmailTemplateId == _templateId && v.PublishFromUtc != null));
    }

    // ── Resolving which version is live, as the clock moves ─────────────────

    [Fact]
    public async Task AVersionScheduledForLater_IsNotSentBeforeItStarts()
    {
        await using var ctx = fixture.CreateContext();
        var now = DateTime.UtcNow;
        var clock = new FakeTimeProvider(now);
        var sut = Sut(ctx, clock);

        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V1", "V1 body" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V2", "V2 body" + UnsubscribeSuffix, "admin");
        await sut.ScheduleVersionAsync(_templateId, 2, now.AddHours(1), null, "admin");

        var live = await sut.RenderPublishedAsync(_key, Values());
        Assert.Equal("V1", live!.Subject);
        var summary = await sut.GetByKeyAsync(_key);
        Assert.Equal(1, summary!.PublishedVersion);
    }

    // Two editors on one template. A presses Publish with A's words, and B's Save lands between
    // A's save and A's publish. Publishing then would send B's words, which nobody checked for
    // publishing, so the publish is refused and the live version stays as it was.
    [Fact]
    public async Task SaveAndPublish_WhenAnotherEditorSavesInBetween_IsRefused_AndPublishesNothing()
    {
        await using var setup = fixture.CreateContext();
        var sut0 = Sut(setup);
        await sut0.GetOrCreateDraftAsync(_templateId, "admin");
        await sut0.SaveDraftAsync(_templateId, "V1", "V1 body" + UnsubscribeSuffix, "admin");
        await sut0.PublishDraftAsync(_templateId, "admin");

        await using var ctxA = fixture.CreateContext();
        await using var ctxB = fixture.CreateContext();
        var outcome = await Sut(ctxA).SaveAndPublishAsync(
            _templateId, "A", "A body" + UnsubscribeSuffix, "editor-a", CancellationToken.None,
            beforePublish: () => Sut(ctxB).SaveDraftAsync(_templateId, "B", "B body" + UnsubscribeSuffix, "editor-b"));

        Assert.Equal(TemplatePublishStatus.Invalid, outcome.Status);
        Assert.Contains(outcome.Errors, e => e.Field == "Body" && e.Message.StartsWith("Someone else changed this email"));
        await using var verify = fixture.CreateContext();
        var live = await Sut(verify).RenderPublishedAsync(_key, Values());
        Assert.Equal("V1", live!.Subject);
    }

    // ── Saves from a page another editor saved over ─────────────────────────

    private async Task<TemplateRevision> RevisionShownAsync()
    {
        await using var ctx = fixture.CreateContext();
        var detail = (await Sut(ctx).GetDetailAsync(_templateId))!;
        var shown = detail.Draft ?? detail.Published!;
        return new TemplateRevision(shown.VersionId, shown.MinorVersion);
    }

    private async Task PublishFirstVersionAsync()
    {
        await using var setup = fixture.CreateContext();
        var sut = Sut(setup);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V1", "V1 body" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");
    }

    // A and B open the same draft. A saves. B's save from the page A saved over is refused, so A's
    // words are not lost to a last-writer-wins save.
    [Fact]
    public async Task SaveAtRevision_FromADraftAnotherEditorSavedOver_IsStale_AndKeepsTheirWords()
    {
        await PublishFirstVersionAsync();
        await using (var start = fixture.CreateContext())
        {
            await Sut(start).GetOrCreateDraftAsync(_templateId, "admin");
            await Sut(start).SaveDraftAsync(_templateId, "Draft", "Draft body" + UnsubscribeSuffix, "admin");
        }
        var shown = await RevisionShownAsync();

        TemplateSaveStatus a, b;
        await using (var ctxA = fixture.CreateContext())
            a = await Sut(ctxA).SaveDraftAtRevisionAsync(_templateId, "A", "A body" + UnsubscribeSuffix, "editor-a", shown);
        await using (var ctxB = fixture.CreateContext())
            b = await Sut(ctxB).SaveDraftAtRevisionAsync(_templateId, "B", "B body" + UnsubscribeSuffix, "editor-b", shown);

        Assert.Equal(TemplateSaveStatus.Saved, a);
        Assert.Equal(TemplateSaveStatus.Stale, b);
        await using var verify = fixture.CreateContext();
        Assert.Equal("A", (await Sut(verify).GetDetailAsync(_templateId))!.Draft!.Subject);
    }

    // There is no draft yet: both pages showed the live version. The first save starts the draft,
    // and the second is refused rather than writing over it.
    [Fact]
    public async Task SaveAtRevision_FromTheLiveVersion_AfterAnotherEditorStartedAndSavedTheDraft_IsStale()
    {
        await PublishFirstVersionAsync();
        var shown = await RevisionShownAsync();

        TemplateSaveStatus a, b;
        await using (var ctxA = fixture.CreateContext())
            a = await Sut(ctxA).SaveDraftAtRevisionAsync(_templateId, "A", "A body" + UnsubscribeSuffix, "editor-a", shown);
        await using (var ctxB = fixture.CreateContext())
            b = await Sut(ctxB).SaveDraftAtRevisionAsync(_templateId, "B", "B body" + UnsubscribeSuffix, "editor-b", shown);

        Assert.Equal(TemplateSaveStatus.Saved, a);
        Assert.Equal(TemplateSaveStatus.Stale, b);
        await using var verify = fixture.CreateContext();
        Assert.Equal("A", (await Sut(verify).GetDetailAsync(_templateId))!.Draft!.Subject);
    }

    // One editor saving twice: each save comes from the page the previous save led to.
    [Fact]
    public async Task SaveAtRevision_TwiceInARow_FromTheRevisionEachSaveLeft_BothSave()
    {
        await PublishFirstVersionAsync();

        await using var ctx = fixture.CreateContext();
        var first = await Sut(ctx).SaveDraftAtRevisionAsync(
            _templateId, "One", "One body" + UnsubscribeSuffix, "admin", await RevisionShownAsync());
        var second = await Sut(ctx).SaveDraftAtRevisionAsync(
            _templateId, "Two", "Two body" + UnsubscribeSuffix, "admin", await RevisionShownAsync());

        Assert.Equal(TemplateSaveStatus.Saved, first);
        Assert.Equal(TemplateSaveStatus.Saved, second);
        await using var verify = fixture.CreateContext();
        Assert.Equal("Two", (await Sut(verify).GetDetailAsync(_templateId))!.Draft!.Subject);
    }

    // The page showed a draft. Another editor then saved their own words and published them, so
    // the next draft starts from words this page never showed. The save is refused.
    [Fact]
    public async Task SaveAtRevision_FromADraftAnotherEditorThenPublishedOver_IsStale()
    {
        await PublishFirstVersionAsync();
        await using (var start = fixture.CreateContext())
        {
            await Sut(start).GetOrCreateDraftAsync(_templateId, "admin");
            await Sut(start).SaveDraftAsync(_templateId, "Draft", "Draft body" + UnsubscribeSuffix, "admin");
        }
        var shown = await RevisionShownAsync();
        await using (var other = fixture.CreateContext())
        {
            var published = await Sut(other).SaveAndPublishAsync(
                _templateId, "B", "B body" + UnsubscribeSuffix, "editor-b", shown);
            Assert.Equal(TemplatePublishStatus.Published, published.Status);
        }

        await using var ctx = fixture.CreateContext();
        var status = await Sut(ctx).SaveDraftAtRevisionAsync(
            _templateId, "A", "A body" + UnsubscribeSuffix, "editor-a", shown);

        Assert.Equal(TemplateSaveStatus.Stale, status);
        await using var verify = fixture.CreateContext();
        var detail = (await Sut(verify).GetDetailAsync(_templateId))!;
        Assert.Equal("B", detail.Published!.Subject);
        // The save starts a draft before it can check the revision. That draft holds the live
        // words, not this editor's.
        Assert.Equal("B", detail.Draft?.Subject ?? "B");
    }

    [Fact]
    public async Task SaveAtRevision_WithNoRevision_Saves()
    {
        await PublishFirstVersionAsync();
        await using var ctx = fixture.CreateContext();

        var status = await Sut(ctx).SaveDraftAtRevisionAsync(
            _templateId, "Plain", "Plain body" + UnsubscribeSuffix, "admin", expectedRevision: null);

        Assert.Equal(TemplateSaveStatus.Saved, status);
    }

    // Publish posts the same revision. Publishing from a page another editor saved over is refused
    // before anything is saved or published.
    [Fact]
    public async Task SaveAndPublishAtRevision_FromAPageAnotherEditorSavedOver_IsRefused()
    {
        await PublishFirstVersionAsync();
        var shown = await RevisionShownAsync();
        await using (var other = fixture.CreateContext())
        {
            await Sut(other).SaveDraftAtRevisionAsync(_templateId, "B", "B body" + UnsubscribeSuffix, "editor-b", shown);
        }

        await using var ctx = fixture.CreateContext();
        var outcome = await Sut(ctx).SaveAndPublishAsync(
            _templateId, "A", "A body" + UnsubscribeSuffix, "editor-a", shown);

        Assert.Equal(TemplatePublishStatus.Invalid, outcome.Status);
        Assert.Contains(outcome.Errors, e => e.Message == TemplateRevisionMessages.StaleSave);
        await using var verify = fixture.CreateContext();
        var detail = (await Sut(verify).GetDetailAsync(_templateId))!;
        Assert.Equal("V1", detail.Published!.Subject);
        Assert.Equal("B", detail.Draft!.Subject);
    }

    [Fact]
    public async Task SaveAndPublish_PublishesThePostedWords()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        var outcome = await sut.SaveAndPublishAsync(_templateId, "A", "A body" + UnsubscribeSuffix, "editor-a");

        Assert.Equal(TemplatePublishStatus.Published, outcome.Status);
        await using var verify = fixture.CreateContext();
        var live = await Sut(verify).RenderPublishedAsync(_key, Values());
        Assert.Equal("A", live!.Subject);
    }

    [Fact]
    public async Task SaveAndPublish_OnAnArchivedTemplate_PublishesNothing()
    {
        await using (var archive = fixture.CreateContext())
        {
            await archive.EmailTemplates.Where(t => t.Id == _templateId)
                .ExecuteUpdateAsync(set => set.SetProperty(t => t.ArchivedAtUtc, DateTime.UtcNow));
        }
        await using var ctx = fixture.CreateContext();

        var outcome = await Sut(ctx).SaveAndPublishAsync(_templateId, "A", "A body" + UnsubscribeSuffix, "editor-a");

        Assert.Equal(TemplatePublishStatus.NothingToPublish, outcome.Status);
        await using var verify = fixture.CreateContext();
        Assert.False(await verify.EmailTemplateVersions.AnyAsync(v => v.EmailTemplateId == _templateId));
    }

    // Saving the same future window twice (a double click, or two administrators) changes nothing
    // the second time, so it must not add a second "scheduled" row to the history.
    [Fact]
    public async Task SchedulingTheSameFutureWindowTwice_WritesOneEvent_AndSaysNoChange()
    {
        await using var ctx = fixture.CreateContext();
        var now = DateTime.UtcNow;
        var sut = Sut(ctx, new FakeTimeProvider(now));
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V1", "V1 body" + UnsubscribeSuffix, "admin");
        var from = now.AddHours(1).AddTicks(7);
        var to = now.AddHours(5).AddTicks(3);

        var first = await sut.ScheduleVersionAsync(_templateId, 1, from, to, "admin");
        var second = await sut.ScheduleVersionAsync(_templateId, 1, from, to, "admin");

        Assert.Equal(TemplateScheduleStatus.Scheduled, first.Status);
        Assert.Equal(TemplateScheduleStatus.NoChange, second.Status);
        await using var verify = fixture.CreateContext();
        Assert.Equal(1, await verify.EmailTemplateEvents.CountAsync(e =>
            e.EmailTemplateId == _templateId && e.Action == EmailTemplateEventActions.VersionScheduled));
    }

    // The schedule page shows the words as they were when it was opened. If someone saves the
    // draft meanwhile, the dates must not be applied to words the administrator never saw.
    [Fact]
    public async Task Scheduling_WithAStaleMinorVersion_IsRefused_AndChangesNothing()
    {
        await using var ctx = fixture.CreateContext();
        var now = DateTime.UtcNow;
        var sut = Sut(ctx, new FakeTimeProvider(now));
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V1", "V1 body" + UnsubscribeSuffix, "admin");
        var seen = (await sut.GetVersionAsync(_templateId, 1))!.MinorVersion;
        await sut.SaveDraftAsync(_templateId, "V1 edited", "V1 edited body" + UnsubscribeSuffix, "other-admin");

        var outcome = await sut.ScheduleVersionAsync(
            _templateId, 1, now.AddHours(1), null, "admin", expectedMinorVersion: seen);

        Assert.Equal(TemplateScheduleStatus.Invalid, outcome.Status);
        Assert.Contains(outcome.Errors, e => e.Message == TemplateRevisionMessages.ChangedWhilePublishing);
        await using var verify = fixture.CreateContext();
        Assert.Equal(0, await verify.EmailTemplateEvents.CountAsync(e =>
            e.EmailTemplateId == _templateId && e.Action == EmailTemplateEventActions.VersionScheduled));
    }

    [Fact]
    public async Task Scheduling_WithTheCurrentMinorVersion_Succeeds()
    {
        await using var ctx = fixture.CreateContext();
        var now = DateTime.UtcNow;
        var sut = Sut(ctx, new FakeTimeProvider(now));
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V1", "V1 body" + UnsubscribeSuffix, "admin");
        var seen = (await sut.GetVersionAsync(_templateId, 1))!.MinorVersion;

        var outcome = await sut.ScheduleVersionAsync(
            _templateId, 1, now.AddHours(1), null, "admin", expectedMinorVersion: seen);

        Assert.Equal(TemplateScheduleStatus.Scheduled, outcome.Status);
    }

    [Fact]
    public async Task AScheduledVersion_IsSentOnceItsStartPasses()
    {
        await using var ctx = fixture.CreateContext();
        var now = DateTime.UtcNow;
        var clock = new FakeTimeProvider(now);
        var sut = Sut(ctx, clock);

        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V1", "V1 body" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V2", "V2 body" + UnsubscribeSuffix, "admin");
        await sut.ScheduleVersionAsync(_templateId, 2, now.AddHours(1), null, "admin");

        clock.Set(now.AddHours(2));

        var live = await sut.RenderPublishedAsync(_key, Values());
        Assert.Equal("V2", live!.Subject);
    }

    [Fact]
    public async Task AVersionWithAnEndDate_StopsBeingSentWhenItEnds_AndTheEarlierVersionReturns()
    {
        await using var ctx = fixture.CreateContext();
        var now = DateTime.UtcNow;
        // The schedule rules refuse an explicit start in the past (only "now" or a future date), so
        // v1's already-open window is set up the way it would really happen: published while the
        // clock was a day behind where the rest of the test runs.
        var clock = new FakeTimeProvider(now.AddDays(-1));
        var sut = Sut(ctx, clock);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V1", "V1 body" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        clock.Set(now);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V2", "V2 body" + UnsubscribeSuffix, "admin");
        await sut.ScheduleVersionAsync(_templateId, 2, now.AddHours(1), now.AddHours(3), "admin");

        clock.Set(now.AddHours(2));
        Assert.Equal("V2", (await sut.RenderPublishedAsync(_key, Values()))!.Subject);

        clock.Set(now.AddHours(4));
        Assert.Equal("V1", (await sut.RenderPublishedAsync(_key, Values()))!.Subject);
    }

    [Fact]
    public async Task WhenTheOnlyWindowHasEnded_NothingIsSent()
    {
        await using var ctx = fixture.CreateContext();
        var now = DateTime.UtcNow;
        var clock = new FakeTimeProvider(now);
        var sut = Sut(ctx, clock);

        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V1", "V1 body" + UnsubscribeSuffix, "admin");
        await sut.ScheduleVersionAsync(_templateId, 1, now.AddHours(-2), now.AddHours(-1), "admin");

        Assert.Null(await sut.RenderPublishedAsync(_key, Values()));
        var summary = await sut.GetByKeyAsync(_key);
        Assert.Null(summary!.PublishedVersion);
    }

    [Fact]
    public async Task ADeletedVersion_IsNeverSent_EvenIfItsWindowIsOpen()
    {
        await using var ctx = fixture.CreateContext();
        var now = DateTime.UtcNow;
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V1", "V1 body" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        var row = await ctx.EmailTemplateVersions.SingleAsync(v => v.EmailTemplateId == _templateId);
        row.DeletedAtUtc = now;
        row.DeletedBy = "admin";
        await ctx.SaveChangesAsync();

        Assert.Null(await sut.RenderPublishedAsync(_key, Values()));
    }

    [Fact]
    public async Task RenderVersionById_StillRendersAVersionWhoseWindowHasEnded()
    {
        // The invariant the outbox depends on: a send records the version it rendered, and that
        // version must keep rendering whatever happens to its window afterwards.
        await using var ctx = fixture.CreateContext();
        var now = DateTime.UtcNow;
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V1", "V1 body" + UnsubscribeSuffix, "admin");
        await sut.ScheduleVersionAsync(_templateId, 1, now.AddHours(-2), now.AddHours(-1), "admin");

        var row = await ctx.EmailTemplateVersions.SingleAsync(v => v.EmailTemplateId == _templateId);
        var rendered = await sut.RenderVersionByIdAsync(row.Id, Values());

        Assert.Equal("V1", rendered!.Subject);
    }

    [Fact]
    public async Task AVersionUsedByASend_StillRendersForTheOutbox()
    {
        // The service itself refuses to delete a version a send has used (see
        // AVersionUsedByASend_CannotBeDeleted_AndTheCountIsReported in the deletion-guard tests), so
        // the one way left to prove RenderVersionByIdAsync's own "no deletion filter, deliberately"
        // comment is to flag the row deleted directly and confirm it still renders exactly as the
        // outbox needs it to for a send already on its way out.
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V1", "V1 body" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        var row = await ctx.EmailTemplateVersions.SingleAsync(v => v.EmailTemplateId == _templateId);
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = Guid.NewGuid(), Kind = "PageChanged", Subject = "s", EmailTemplateVersionId = row.Id,
            CreatedAtUtc = DateTime.UtcNow, RecipientCount = 1
        });
        row.DeletedAtUtc = DateTime.UtcNow;
        row.DeletedBy = "admin";
        await ctx.SaveChangesAsync();

        var rendered = await sut.RenderVersionByIdAsync(row.Id, Values());

        Assert.NotNull(rendered);
        Assert.Equal("V1", rendered!.Subject);
    }

    [Fact]
    public async Task TheDraft_IsTheNewestVersionWithNoDates()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V1", "V1 body" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        var draft = await sut.GetOrCreateDraftAsync(_templateId, "admin");

        Assert.Equal(2, draft!.VersionId);
        var summary = await sut.GetByKeyAsync(_key);
        Assert.Equal(2, summary!.DraftVersion);
    }

    [Fact]
    public async Task AScheduledNewestVersion_MeansThereIsNoDraft_AndTheNextDraftCopiesIt()
    {
        // A scheduled-but-not-yet-live version has dates, so DraftVersionOf must not mistake it for
        // an editable draft — and the next GetOrCreateDraftAsync has to copy its words, the same as
        // it would copy a published version's, not start from blank.
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "Future subject", "Future body" + UnsubscribeSuffix, "admin");
        await sut.ScheduleVersionAsync(_templateId, 1, DateTime.UtcNow.AddDays(1), null, "admin");

        var summary = await sut.GetByKeyAsync(_key);
        Assert.Null(summary!.DraftVersion);

        var draft = await sut.GetOrCreateDraftAsync(_templateId, "admin");

        Assert.Equal(2, draft!.VersionId);
        Assert.Equal("Future subject", draft.Subject);
    }

    [Fact]
    public async Task ANewVersionNumber_IsNeverReused_AfterADeletion()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        var draft = await sut.GetOrCreateDraftAsync(_templateId, "admin");
        Assert.Equal(1, draft!.VersionId);
        await sut.DeleteVersionAsync(_templateId, 1, "admin");

        var next = await sut.GetOrCreateDraftAsync(_templateId, "admin");

        Assert.Equal(2, next!.VersionId);
    }

    [Fact]
    public async Task Summary_ReportsTheNextScheduledVersionAndWhenItStarts()
    {
        await using var ctx = fixture.CreateContext();
        var now = DateTime.UtcNow;
        var sut = Sut(ctx);
        var from = now.AddDays(3);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V1", "V1 body" + UnsubscribeSuffix, "admin");
        await sut.ScheduleVersionAsync(_templateId, 1, from, null, "admin");

        var summary = await sut.GetByKeyAsync(_key);

        Assert.Equal(1, summary!.NextScheduledVersion);
        // Postgres timestamptz rounds to microseconds, so a tick-precision literal never survives a
        // round trip exactly — same tolerance every other date-round-trip assertion in this suite uses.
        Assert.True((from - summary.NextScheduledFromUtc!.Value).Duration() < TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task GetVersions_HidesDeletedVersions()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.DeleteVersionAsync(_templateId, 1, "admin");
        await sut.GetOrCreateDraftAsync(_templateId, "admin");

        var versions = await sut.GetVersionsAsync(_templateId);

        Assert.Single(versions);
        Assert.Equal(2, versions[0].VersionId);
    }

    // ── Scheduling ────────────────────────────────────────────────────────────

    [Fact]
    public async Task ScheduleVersion_WithAFutureStart_LeavesTheCurrentVersionLiveUntilThen()
    {
        await using var ctx = fixture.CreateContext();
        var now = DateTime.UtcNow;
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V1", "V1 body" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V2", "V2 body" + UnsubscribeSuffix, "admin");

        var outcome = await sut.ScheduleVersionAsync(_templateId, 2, now.AddDays(1), null, "admin");

        Assert.Equal(TemplateScheduleStatus.Scheduled, outcome.Status);
        var summary = await sut.GetByKeyAsync(_key);
        Assert.Equal(1, summary!.PublishedVersion);
    }

    [Fact]
    public async Task ScheduleVersion_RefusesInvalidWords()
    {
        await using var ctx = fixture.CreateContext();
        var now = DateTime.UtcNow;
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "S", "{{Nope}}", "admin");

        var outcome = await sut.ScheduleVersionAsync(_templateId, 1, now.AddDays(1), null, "admin");

        Assert.Equal(TemplateScheduleStatus.Invalid, outcome.Status);
        var reloaded = await ctx.EmailTemplateVersions.SingleAsync(v => v.EmailTemplateId == _templateId);
        Assert.Null(reloaded.PublishFromUtc);
        Assert.Null(reloaded.PublishToUtc);
    }

    [Fact]
    public async Task ScheduleVersion_RefusesAnEndBeforeTheStart()
    {
        await using var ctx = fixture.CreateContext();
        var now = DateTime.UtcNow;
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "S", "B" + UnsubscribeSuffix, "admin");

        var outcome = await sut.ScheduleVersionAsync(_templateId, 1, now.AddDays(2), now.AddDays(1), "admin");

        Assert.Equal(TemplateScheduleStatus.Invalid, outcome.Status);
        Assert.Contains(outcome.Errors, e => e.Field == "EndAt");
    }

    [Fact]
    public async Task ScheduleVersion_CannotMoveTheStartOfTheLiveVersion()
    {
        await using var ctx = fixture.CreateContext();
        var now = DateTime.UtcNow;
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "S", "B" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        var outcome = await sut.ScheduleVersionAsync(_templateId, 1, now.AddDays(-2), null, "admin");

        Assert.Equal(TemplateScheduleStatus.Invalid, outcome.Status);
        Assert.Contains(outcome.Errors, e => e.Field == "StartAt");
    }

    [Fact]
    public async Task ScheduleVersion_CanEndTheLiveVersion()
    {
        await using var ctx = fixture.CreateContext();
        var now = DateTime.UtcNow;
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "S", "B" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");
        var current = await ctx.EmailTemplateVersions.SingleAsync(v => v.EmailTemplateId == _templateId);

        var outcome = await sut.ScheduleVersionAsync(
            _templateId, 1, current.PublishFromUtc, now.AddDays(1), "admin");

        Assert.Equal(TemplateScheduleStatus.Scheduled, outcome.Status);
    }

    [Fact]
    public async Task ScheduleVersion_OnAPastVersion_SendsItsWordsAgain()
    {
        await using var ctx = fixture.CreateContext();
        var now = DateTime.UtcNow;
        var clock = new FakeTimeProvider(now);
        var sut = Sut(ctx, clock);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V1", "V1 body" + UnsubscribeSuffix, "admin");
        await sut.ScheduleVersionAsync(_templateId, 1, now.AddHours(-2), now.AddHours(-1), "admin");

        var outcome = await sut.ScheduleVersionAsync(_templateId, 1, now.AddHours(1), null, "admin");

        Assert.Equal(TemplateScheduleStatus.Scheduled, outcome.Status);
    }

    [Fact]
    public async Task ScheduleVersion_RecordsWhoSetTheDates()
    {
        await using var ctx = fixture.CreateContext();
        var now = DateTime.UtcNow;
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "S", "B" + UnsubscribeSuffix, "admin");

        await sut.ScheduleVersionAsync(_templateId, 1, now.AddDays(1), null, "scheduler");

        var reloaded = await ctx.EmailTemplateVersions.SingleAsync(v => v.EmailTemplateId == _templateId);
        Assert.Equal("scheduler", reloaded.PublishedBy);
        Assert.NotNull(reloaded.PublishedAtUtc);
    }

    [Fact]
    public async Task ScheduleVersion_OnADeletedVersion_IsNotFound()
    {
        await using var ctx = fixture.CreateContext();
        var now = DateTime.UtcNow;
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.DeleteVersionAsync(_templateId, 1, "admin");

        var outcome = await sut.ScheduleVersionAsync(_templateId, 1, now.AddDays(1), null, "admin");

        Assert.Equal(TemplateScheduleStatus.NotFound, outcome.Status);
    }

    [Fact]
    public async Task CancelSchedule_TurnsAScheduledVersionBackIntoOneWithNoDates()
    {
        await using var ctx = fixture.CreateContext();
        var now = DateTime.UtcNow;
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "S", "B" + UnsubscribeSuffix, "admin");
        await sut.ScheduleVersionAsync(_templateId, 1, now.AddDays(1), null, "admin");

        var outcome = await sut.CancelScheduleAsync(_templateId, 1, "admin");

        Assert.Equal(TemplateScheduleStatus.Scheduled, outcome.Status);
        var reloaded = await ctx.EmailTemplateVersions.SingleAsync(v => v.EmailTemplateId == _templateId);
        Assert.Null(reloaded.PublishFromUtc);
        Assert.Null(reloaded.PublishToUtc);
    }

    [Fact]
    public async Task CancelSchedule_RefusesAVersionThatHasStarted()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "S", "B" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        var outcome = await sut.CancelScheduleAsync(_templateId, 1, "admin");

        Assert.Equal(TemplateScheduleStatus.Invalid, outcome.Status);
        var reloaded = await ctx.EmailTemplateVersions.SingleAsync(v => v.EmailTemplateId == _templateId);
        Assert.NotNull(reloaded.PublishFromUtc);
    }

    [Fact]
    public async Task SchedulingAVersion_WritesAnAuditEntry()
    {
        await using var ctx = fixture.CreateContext();
        var now = DateTime.UtcNow;
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "S", "B" + UnsubscribeSuffix, "admin");

        await sut.ScheduleVersionAsync(_templateId, 1, now.AddDays(1), null, "admin");

        var audited = await ctx.AuditEntries
            .Where(a => a.EntityType == nameof(EmailTemplateVersion))
            .OrderByDescending(a => a.Timestamp)
            .FirstOrDefaultAsync();
        Assert.NotNull(audited);
        Assert.Contains("PublishFromUtc", audited!.ChangedColumns ?? string.Empty);
    }

    // ── Deleting versions ─────────────────────────────────────────────────────

    [Fact]
    public async Task AnEndedVersionNoSendUsed_CanBeDeleted()
    {
        // Distinct from ADraft_CanBeDeleted: this version was genuinely live at one point and has
        // since been superseded, not merely never published — the deletion guard's "not live right
        // now" check has to hold for both shapes.
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx, clock);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V1", "V1 body" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        clock.Set(clock.GetUtcNow().AddMinutes(1));
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "V2", "V2 body" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        var outcome = await sut.DeleteVersionAsync(_templateId, 1, "admin");

        Assert.Equal(TemplateVersionDeleteStatus.Deleted, outcome.Status);
        var versions = await sut.GetVersionsAsync(_templateId);
        Assert.DoesNotContain(versions, v => v.VersionId == 1);
        Assert.Contains(versions, v => v.VersionId == 2 && v.IsLive);
    }

    [Fact]
    public async Task ADraft_CanBeDeleted_AndDisappearsFromTheHistory()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");

        var outcome = await sut.DeleteVersionAsync(_templateId, 1, "admin");

        Assert.Equal(TemplateVersionDeleteStatus.Deleted, outcome.Status);
        Assert.Empty(await sut.GetVersionsAsync(_templateId));
    }

    [Fact]
    public async Task TheLiveVersion_CannotBeDeleted()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "S", "B" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        var outcome = await sut.DeleteVersionAsync(_templateId, 1, "admin");

        Assert.Equal(TemplateVersionDeleteStatus.Refused, outcome.Status);
        Assert.Equal(TemplateVersionDeleteBlock.IsLive, outcome.Block);
    }

    [Fact]
    public async Task AScheduledVersion_CannotBeDeleted_UntilItsScheduleIsCancelled()
    {
        await using var ctx = fixture.CreateContext();
        var now = DateTime.UtcNow;
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "S", "B" + UnsubscribeSuffix, "admin");
        await sut.ScheduleVersionAsync(_templateId, 1, now.AddDays(1), null, "admin");

        var blocked = await sut.DeleteVersionAsync(_templateId, 1, "admin");
        Assert.Equal(TemplateVersionDeleteBlock.IsScheduled, blocked.Block);

        await sut.CancelScheduleAsync(_templateId, 1, "admin");
        var allowed = await sut.DeleteVersionAsync(_templateId, 1, "admin");
        Assert.Equal(TemplateVersionDeleteStatus.Deleted, allowed.Status);
    }

    [Fact]
    public async Task AVersionUsedByASend_CannotBeDeleted_AndTheCountIsReported()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "S", "B" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");
        var version = await ctx.EmailTemplateVersions.SingleAsync(v => v.EmailTemplateId == _templateId);

        // End the window first so the version is neither live nor scheduled — isolating the
        // used-by-send refusal from the live-version refusal.
        await TemplateWindowTestHelper.EndWindowAsync(sut, _templateId, 1, version.PublishFromUtc);

        var sendId = Guid.NewGuid();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = sendId, Kind = "PageChanged", Subject = "s", EmailTemplateVersionId = version.Id,
            CreatedAtUtc = DateTime.UtcNow, RecipientCount = 1
        });
        await ctx.SaveChangesAsync();

        var outcome = await sut.DeleteVersionAsync(_templateId, 1, "admin");

        Assert.Equal(TemplateVersionDeleteStatus.Refused, outcome.Status);
        Assert.Equal(TemplateVersionDeleteBlock.UsedBySends, outcome.Block);
        Assert.Equal(1, outcome.SendCount);

        await ctx.NotificationSends.Where(s => s.Id == sendId).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task DeletingAVersion_KeepsTheRowAndRecordsWhoDeletedIt()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");

        await sut.DeleteVersionAsync(_templateId, 1, "deleter");

        var reloaded = await ctx.EmailTemplateVersions.SingleAsync(v => v.EmailTemplateId == _templateId);
        Assert.NotNull(reloaded.DeletedAtUtc);
        Assert.Equal("deleter", reloaded.DeletedBy);
    }

    [Fact]
    public async Task DeletingAVersion_WritesAnAuditEntry()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");

        await sut.DeleteVersionAsync(_templateId, 1, "admin");

        var audited = await ctx.AuditEntries
            .Where(a => a.EntityType == nameof(EmailTemplateVersion) && a.Action == "Update")
            .OrderByDescending(a => a.Timestamp)
            .FirstOrDefaultAsync();
        Assert.NotNull(audited);
        Assert.Contains("DeletedAtUtc", audited!.ChangedColumns ?? string.Empty);
    }

    [Fact]
    public async Task DeletingAVersionTwice_IsNotFoundTheSecondTime()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.DeleteVersionAsync(_templateId, 1, "admin");

        var second = await sut.DeleteVersionAsync(_templateId, 1, "admin");

        Assert.Equal(TemplateVersionDeleteStatus.NotFound, second.Status);
    }

    [Fact]
    public async Task CheckDelete_ReportsTheSameReasonAsDelete_WithoutChangingAnything()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "S", "B" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        var checkResult = await sut.CheckDeleteAsync(_templateId, 1);

        Assert.Equal(TemplateVersionDeleteStatus.Refused, checkResult.Status);
        Assert.Equal(TemplateVersionDeleteBlock.IsLive, checkResult.Block);
        var reloaded = await ctx.EmailTemplateVersions.SingleAsync(v => v.EmailTemplateId == _templateId);
        Assert.Null(reloaded.DeletedAtUtc);
    }

    [Fact]
    public async Task GetVersions_OnlyOffersDeleteWhereItIsAllowed()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "S", "B" + UnsubscribeSuffix, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");
        await sut.GetOrCreateDraftAsync(_templateId, "admin"); // a fresh, deletable draft

        var versions = await sut.GetVersionsAsync(_templateId);

        var live = versions.Single(v => v.VersionId == 1);
        var draft = versions.Single(v => v.VersionId == 2);
        Assert.False(live.CanDelete);
        Assert.Equal(TemplateVersionDeleteBlock.IsLive, live.DeleteBlockedBy);
        Assert.True(draft.CanDelete);
        Assert.Null(draft.DeleteBlockedBy);
    }
}
