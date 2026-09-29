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
        await ctx.EmailTemplateVersions.Where(v => v.EmailTemplateId == _templateId).ExecuteDeleteAsync();
        await ctx.EmailTemplates.Where(t => t.Id == _templateId).ExecuteDeleteAsync();
    }

    private EmailTemplateService Sut(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) => new(ctx);

    private static Dictionary<string, string?> Values(params (string Key, string? Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => p.Value);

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
        // Unlike the single-flag model, publishing again does not clear the earlier version's
        // window — it simply never resolves live again once a later start overtakes it.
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
    public async Task AnEndBeforeTheStart_IsRejectedByTheDatabase()
    {
        // Overlapping windows are allowed (unlike the old one-published-row model), but an inverted
        // window is nonsense whatever the resolver does with it — the check constraint, not a unique
        // index, is what now guards the table.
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
}
