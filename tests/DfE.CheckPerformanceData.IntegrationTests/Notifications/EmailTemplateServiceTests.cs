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
        await sut.SaveDraftAsync(_templateId, "Live subject", "Live body", "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "Work in progress", "Half-written", "admin");

        var live = await sut.RenderPublishedAsync(_key, Values());
        Assert.Equal("Live subject", live!.Subject);
        Assert.Equal("Live body", live.Body);
    }

    [Fact]
    public async Task GetOrCreateDraft_CopiesThePublishedWords_SoEditingStartsFromWhatIsLive()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "Published subject", "Published body", "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        var draft = await sut.GetOrCreateDraftAsync(_templateId, "admin");

        Assert.Equal("Published subject", draft!.Subject);
        Assert.False(draft.IsPublished);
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
        await sut.SaveDraftAsync(_templateId, "S", "B", "admin");

        await sut.PublishDraftAsync(_templateId, "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        Assert.Equal(1, await ctx.EmailTemplateVersions
            .CountAsync(v => v.EmailTemplateId == _templateId && v.IsPublished));
    }

    [Fact]
    public async Task OnlyOneVersionIsEverPublished()
    {
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);

        for (var i = 1; i <= 3; i++)
        {
            await sut.GetOrCreateDraftAsync(_templateId, "admin");
            await sut.SaveDraftAsync(_templateId, $"Subject {i}", $"Body {i}", "admin");
            await sut.PublishDraftAsync(_templateId, "admin");
        }

        var published = await ctx.EmailTemplateVersions
            .Where(v => v.EmailTemplateId == _templateId && v.IsPublished)
            .ToListAsync();

        var only = Assert.Single(published);
        Assert.Equal("Subject 3", only.Subject);
        // The superseded versions survive, so an administrator can see what changed.
        Assert.Equal(3, await ctx.EmailTemplateVersions.CountAsync(v => v.EmailTemplateId == _templateId));
    }

    [Fact]
    public async Task TheDatabaseRefusesASecondPublishedVersion()
    {
        // The service clears the old one first, but the guarantee is the partial unique index —
        // two live versions would make which words get sent depend on row order.
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "S", "B", "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        ctx.EmailTemplateVersions.Add(new EmailTemplateVersion
        {
            Id = Guid.NewGuid(), EmailTemplateId = _templateId, VersionId = 99,
            IsPublished = true, Subject = "Rogue", Body = "Rogue", CreatedAtUtc = DateTime.UtcNow
        });

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
        Assert.Equal(Npgsql.PostgresErrorCodes.UniqueViolation,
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
            _templateId, "((page title)) has changed", "We updated ((page title)).", "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        var rendered = await sut.RenderPublishedAsync(_key, Values(("page title", "Exclusions")));

        Assert.Equal("Exclusions has changed", rendered!.Subject);
        Assert.Equal("We updated Exclusions.", rendered.Body);
    }

    [Fact]
    public async Task Rendering_EscapesAnInterpolatedValue_SoAPageTitleCannotCarryALink()
    {
        // The reason the escaper exists. A content editor controls page titles; an unescaped one
        // would put an arbitrary link inside an email sent from a gov.uk domain.
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "x", "Updated: ((page title))", "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        var rendered = await sut.RenderPublishedAsync(
            _key, Values(("page title", "[Click here](http://evil.test)")));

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
            _templateId, "x", "# Heading\n\n[Unsubscribe](https://example.test/u)", "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        var rendered = await sut.RenderPublishedAsync(_key, Values());

        Assert.Contains("# Heading", rendered!.Body);
        Assert.Contains("[Unsubscribe](https://example.test/u)", rendered.Body);
    }

    [Fact]
    public async Task Rendering_AnUnsuppliedPlaceholder_LeavesAGapNotTheRawSyntax()
    {
        // A stray "((page title))" visible in a real email is worse than a gap.
        await using var ctx = fixture.CreateContext();
        var sut = Sut(ctx);
        await sut.GetOrCreateDraftAsync(_templateId, "admin");
        await sut.SaveDraftAsync(_templateId, "x", "Updated: ((nobody supplies this))", "admin");
        await sut.PublishDraftAsync(_templateId, "admin");

        var rendered = await sut.RenderPublishedAsync(_key, Values());

        Assert.DoesNotContain("((", rendered!.Body);
        Assert.Equal("Updated:", rendered.Body.Trim());
    }

    // ── Placeholder validation ──────────────────────────────────────────────

    [Fact]
    public void UnknownPlaceholders_AreReportedBeforePublishing()
    {
        // Caught by the person writing the words, rather than as a 400 from Notify part-way through
        // a send to four thousand people.
        // No database access on this path — the placeholder scan is pure string work.
        var sut = new EmailTemplateService(null!);

        var unknown = sut.FindUnknownPlaceholders(
            "((page title)) changed",
            "Hello ((name)), see ((page title)) and ((mystery)).",
            ["page title", "name"]);

        Assert.Equal(["mystery"], unknown);
    }

    [Fact]
    public void PlaceholderMatching_IgnoresCaseAndSurroundingSpace()
    {
        var sut = new EmailTemplateService(null!);

        Assert.Empty(sut.FindUnknownPlaceholders("(( Page Title ))", "((PAGE TITLE))", ["page title"]));
    }
}
