using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Startup seeding of the system templates, and the admin-area service additions (create, update
/// details, read-only detail). Uses its own unique keys throughout — the real
/// <see cref="EmailTemplateCatalogue.SystemTemplates"/> keys (<c>page-changed</c> in particular) are
/// inserted directly by other integration test classes, and a shared container means those rows can
/// already exist when this class runs.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class EmailTemplateCatalogueSeedingTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly List<string> _keys = [];
    private readonly List<Guid> _templateIds = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var ids = await ctx.EmailTemplates
            .Where(t => _keys.Contains(t.Key) || _templateIds.Contains(t.Id))
            .Select(t => t.Id)
            .ToListAsync();
        await ctx.EmailTemplateVersions.Where(v => ids.Contains(v.EmailTemplateId)).ExecuteDeleteAsync();
        await ctx.EmailTemplates.Where(t => ids.Contains(t.Id)).ExecuteDeleteAsync();
    }

    private string UniqueKey(string suffix)
    {
        var key = $"{suffix}-{Guid.NewGuid():N}"[..30];
        _keys.Add(key);
        return key;
    }

    private static SystemEmailTemplate SystemTemplate(string key, string trigger = "PagePublished") =>
        new(key, "Test template", "Test description", trigger, "Subject {{PageTitle}}", "Body [link]({{UnsubscribeUrl}})");

    // ── EnsureSystemTemplatesAsync ────────────────────────────────────────────

    [Fact]
    public async Task EnsureSystemTemplates_CreatesEachMissingTemplateAsAPublishedVersionOne()
    {
        // One fixed clock for the seeding write and the live-version reads after it, so a host
        // clock stepping backwards in between cannot make version 1 look not yet started.
        await using var ctx = fixture.CreateContext();
        var sut = new EmailTemplateService(ctx, notifySettings: null, new SteppableTimeProvider(DateTimeOffset.UtcNow));
        var key = UniqueKey("seed");

        var created = await sut.EnsureSystemTemplatesAsync(new[] { SystemTemplate(key) });

        Assert.Equal(1, created);
        var summary = await sut.GetByKeyAsync(key);
        Assert.NotNull(summary);
        Assert.Equal(1, summary!.PublishedVersion);
        Assert.Equal(1, summary.LatestVersion);
        var rendered = await sut.RenderPublishedAsync(
            key, new Dictionary<string, string?> { ["PageTitle"] = "x", ["PageUrl"] = "/x",
                ["ManageUrl"] = "/m", ["UnsubscribeUrl"] = "/u" });
        Assert.NotNull(rendered);
    }

    [Fact]
    public async Task EnsureSystemTemplates_NeverTouchesAnExistingTemplate_EvenOneWithNothingLive()
    {
        await using var ctx = fixture.CreateContext();
        var sut = new EmailTemplateService(ctx);
        var key = UniqueKey("no-live");

        // An administrator could deliberately end a template's window, leaving nothing live. Seeding
        // must not treat that as "missing" and hand it a fresh published version.
        var id = await sut.CreateAsync("Deliberately undated", null, EmailTemplateTriggers.PagePublished, "admin");
        await using var raw = fixture.CreateContext();
        var template = await raw.EmailTemplates.SingleAsync(t => t.Id == id);
        template.Key = key;
        await raw.SaveChangesAsync();

        await using var ctx2 = fixture.CreateContext();
        var created = await new EmailTemplateService(ctx2).EnsureSystemTemplatesAsync(new[] { SystemTemplate(key) });

        Assert.Equal(0, created);
        var summary = await sut.GetByKeyAsync(key);
        Assert.Null(summary!.PublishedVersion);
    }

    [Fact]
    public async Task ListWelcomeTemplate_IsSeededPublished_AndNeverOverwritten()
    {
        // The shipped template's words and trigger, under a key of this test's own. The real key
        // stays as other test classes seeded it, because the database is shared.
        var catalogued = EmailTemplateCatalogue.SystemTemplates
            .Single(t => t.Key == EmailTemplateCatalogue.ListWelcomeKey);
        Assert.Equal(EmailTemplateTriggers.ListJoined, catalogued.Trigger);
        var shipped = catalogued with { Key = UniqueKey("welcome") };

        await using var ctx = fixture.CreateContext();
        var sut = new EmailTemplateService(ctx, notifySettings: null, new SteppableTimeProvider(DateTimeOffset.UtcNow));
        Assert.Equal(1, await sut.EnsureSystemTemplatesAsync(new[] { shipped }));

        var summary = await sut.GetByKeyAsync(shipped.Key);
        Assert.Equal(1, summary!.PublishedVersion);
        Assert.Equal(EmailTemplateTriggers.ListJoined, summary.Trigger);

        // A second run, even with different words, leaves the live version alone.
        await using var ctx2 = fixture.CreateContext();
        var changed = shipped with { DefaultSubject = "Changed {{ListName}}", DefaultBody = "Changed [link]({{UnsubscribeUrl}})" };
        Assert.Equal(0, await new EmailTemplateService(ctx2).EnsureSystemTemplatesAsync(new[] { changed }));
        var again = await new EmailTemplateService(ctx2).GetByKeyAsync(shipped.Key);
        Assert.Equal(1, again!.LatestVersion);
    }

    [Fact]
    public async Task EnsureSystemTemplates_WhenOneKeyLosesARace_StillCreatesTheOthers()
    {
        // Forces the race deterministically: a second context inserts key A's row (with the exact
        // key it will use, since real callers compute the same missing set from the same catalogue)
        // right before this call's own attempt to save it.
        var keyA = UniqueKey("race-a");
        var keyB = UniqueKey("race-b");
        var templates = new[] { SystemTemplate(keyA), SystemTemplate(keyB) };

        await using var ctx = fixture.CreateContext();
        var sut = new EmailTemplateService(ctx);

        var created = await sut.EnsureSystemTemplatesAsync(templates, beforeSave: async () =>
        {
            await using var racer = fixture.CreateContext();
            if (await racer.EmailTemplates.AnyAsync(t => t.Key == keyA)) return;
            await new EmailTemplateService(racer).EnsureSystemTemplatesAsync(new[] { SystemTemplate(keyA) });
        });

        Assert.Equal(1, created); // only B, from this call's own perspective
        var a = await sut.GetByKeyAsync(keyA);
        var b = await sut.GetByKeyAsync(keyB);
        Assert.NotNull(a);
        Assert.NotNull(b);
        Assert.Equal(1, a!.PublishedVersion);
        Assert.Equal(1, b!.PublishedVersion);
    }

    [Fact]
    public async Task EnsureSystemTemplates_IsIdempotent()
    {
        await using var ctx = fixture.CreateContext();
        var sut = new EmailTemplateService(ctx);
        var key = UniqueKey("idempotent");
        var templates = new[] { SystemTemplate(key) };

        var first = await sut.EnsureSystemTemplatesAsync(templates);
        var second = await sut.EnsureSystemTemplatesAsync(templates);

        Assert.Equal(1, first);
        Assert.Equal(0, second);
        var summary = await sut.GetByKeyAsync(key);
        Assert.Equal(1, summary!.LatestVersion);
    }

    [Fact]
    public async Task EnsureSystemTemplates_TwoCallersRacingOnTheSameKey_InsertOnlyOneRow()
    {
        // The shape of a fresh environment with more than one replica starting at once: two
        // callers, each on their own DbContext (their own connection), both see no existing row
        // and both try to insert. The unique index on Key must turn the loser into a no-op rather
        // than an unhandled exception.
        var key = UniqueKey("race");
        var templates = new[] { SystemTemplate(key) };

        await using var ctx1 = fixture.CreateContext();
        await using var ctx2 = fixture.CreateContext();

        await Task.WhenAll(
            new EmailTemplateService(ctx1).EnsureSystemTemplatesAsync(templates),
            new EmailTemplateService(ctx2).EnsureSystemTemplatesAsync(templates));

        await using var verify = fixture.CreateContext();
        var count = await verify.EmailTemplates.CountAsync(t => t.Key == key);
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task EnsureSystemTemplates_NeverTouchesAnExistingTemplate()
    {
        await using var ctx = fixture.CreateContext();
        var sut = new EmailTemplateService(ctx);
        var key = UniqueKey("existing");

        var id = await sut.CreateAsync("Custom name", "Custom description", EmailTemplateTriggers.PagePublished, "admin");
        // CreateAsync derives its own slug key from the name, not the one we generated — insert
        // directly instead so the seeded key collides on purpose.
        await using var raw = fixture.CreateContext();
        var template = await raw.EmailTemplates.SingleAsync(t => t.Id == id);
        template.Key = key;
        await raw.SaveChangesAsync();

        await using var ctx2 = fixture.CreateContext();
        var created = await new EmailTemplateService(ctx2).EnsureSystemTemplatesAsync(new[] { SystemTemplate(key) });

        Assert.Equal(0, created);
        await using var verify = fixture.CreateContext();
        var reloaded = await verify.EmailTemplates.SingleAsync(t => t.Key == key);
        Assert.Equal("Custom name", reloaded.Name);
    }

    // ── CreateAsync ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Create_DerivesAUniqueKeyFromTheName()
    {
        await using var ctx = fixture.CreateContext();
        var sut = new EmailTemplateService(ctx);
        // A GUID keeps the name unique across test runs without needing to replicate the slug
        // algorithm here — only the shape (lowercase, hyphenated, no punctuation) and the
        // collision behaviour are asserted.
        var name = $"Welcome to a list! {Guid.NewGuid():N}";

        var firstId = await sut.CreateAsync(name, null, EmailTemplateTriggers.PagePublished, "admin");
        var secondId = await sut.CreateAsync(name, null, EmailTemplateTriggers.PagePublished, "admin");
        _templateIds.Add(firstId);
        _templateIds.Add(secondId);

        await using var verify = fixture.CreateContext();
        var first = await verify.EmailTemplates.SingleAsync(t => t.Id == firstId);
        var second = await verify.EmailTemplates.SingleAsync(t => t.Id == secondId);

        Assert.StartsWith("welcome-to-a-list-", first.Key);
        Assert.DoesNotContain("!", first.Key);
        Assert.Equal($"{first.Key}-2", second.Key);
    }

    [Fact]
    public async Task Create_WithADifferentlyCasedTrigger_StoresTheCanonicalValue()
    {
        await using var ctx = fixture.CreateContext();
        var sut = new EmailTemplateService(ctx);
        var name = $"Casing check {Guid.NewGuid():N}";

        var id = await sut.CreateAsync(name, null, "pagepublished", "admin");
        _templateIds.Add(id);

        await using var verify = fixture.CreateContext();
        var reloaded = await verify.EmailTemplates.SingleAsync(t => t.Id == id);
        Assert.Equal(EmailTemplateTriggers.PagePublished, reloaded.Trigger);
    }

    [Fact]
    public async Task Create_RefusesAnUnknownTrigger()
    {
        await using var ctx = fixture.CreateContext();
        var sut = new EmailTemplateService(ctx);

        await Assert.ThrowsAsync<ArgumentException>(
            () => sut.CreateAsync("Name", null, "NotARealTrigger", "admin"));
    }

    // ── UpdateDetailsAsync / GetDetailAsync ──────────────────────────────────

    [Fact]
    public async Task UpdateDetails_ChangesNameAndDescriptionOnly()
    {
        await using var ctx = fixture.CreateContext();
        var sut = new EmailTemplateService(ctx);
        var id = await sut.CreateAsync("Original", "Original description", EmailTemplateTriggers.ListSignupConfirmation, "admin");
        _templateIds.Add(id);

        var ok = await sut.UpdateDetailsAsync(id, "Renamed", "New description", "admin2");

        Assert.True(ok);
        await using var verify = fixture.CreateContext();
        var reloaded = await verify.EmailTemplates.SingleAsync(t => t.Id == id);
        Assert.Equal("Renamed", reloaded.Name);
        Assert.Equal("New description", reloaded.Description);
        Assert.Equal(EmailTemplateTriggers.ListSignupConfirmation, reloaded.Trigger);
    }

    [Fact]
    public async Task GetDetail_DoesNotCreateADraft()
    {
        await using var ctx = fixture.CreateContext();
        var sut = new EmailTemplateService(ctx);
        var id = await sut.CreateAsync("No draft yet", null, EmailTemplateTriggers.PagePublished, "admin");
        _templateIds.Add(id);

        await sut.GetDetailAsync(id);
        await sut.GetDetailAsync(id);

        Assert.Empty(await sut.GetVersionsAsync(id));
    }

    [Fact]
    public async Task GetDetail_ReturnsDraftAndPublishedSeparately()
    {
        await using var ctx = fixture.CreateContext();
        var sut = new EmailTemplateService(ctx);
        var id = await sut.CreateAsync("Both states", null, EmailTemplateTriggers.PagePublished, "admin");
        _templateIds.Add(id);

        await sut.GetOrCreateDraftAsync(id, "admin");
        await sut.SaveDraftAsync(id, "S", "B [link]({{UnsubscribeUrl}})", "admin");
        await sut.PublishDraftAsync(id, "admin");
        await sut.GetOrCreateDraftAsync(id, "admin");
        await sut.SaveDraftAsync(id, "S2", "B2", "admin");

        var detail = await sut.GetDetailAsync(id);

        Assert.NotNull(detail!.Published);
        Assert.Equal("S", detail.Published!.Subject);
        Assert.NotNull(detail.Draft);
        Assert.Equal("S2", detail.Draft!.Subject);
    }

    [Fact]
    public async Task DigestTemplates_AreSeededPublished_AndNeverOverwritten()
    {
        await using var ctx = fixture.CreateContext();
        var sut = new EmailTemplateService(ctx, notifySettings: null, new SteppableTimeProvider(DateTimeOffset.UtcNow));
        var catalogued = EmailTemplateCatalogue.SystemTemplates
            .Where(t => t.Trigger == EmailTemplateTriggers.PageDigest).ToList();
        Assert.Equal(["digest-daily", "digest-weekly"], catalogued.Select(t => t.Key).Order().ToList());
        // The shipped words and trigger under keys of this test's own. The real keys stay as other
        // test classes seeded them, because the database is shared.
        var digest = catalogued.Select(t => t with { Key = UniqueKey(t.Key) }).ToList();
        var dailyKey = digest.Single(t => t.DefaultSubject == catalogued.Single(c => c.Key == "digest-daily").DefaultSubject).Key;

        await sut.EnsureSystemTemplatesAsync(digest);

        foreach (var template in digest)
        {
            var summary = await sut.GetByKeyAsync(template.Key);
            Assert.NotNull(summary);
            Assert.Equal(1, summary!.PublishedVersion);
        }

        // An edited version survives a second seeding pass.
        var daily = await sut.GetByKeyAsync(dailyKey);
        await using (var raw = fixture.CreateContext())
        {
            var version = await raw.EmailTemplateVersions.Where(v => v.EmailTemplateId == daily!.Id).SingleAsync();
            version.Subject = "Edited by an administrator";
            await raw.SaveChangesAsync();
        }

        var created = await sut.EnsureSystemTemplatesAsync(digest);

        Assert.Equal(0, created);
        await using var check = fixture.CreateContext();
        Assert.Equal("Edited by an administrator",
            await check.EmailTemplateVersions.Where(v => v.EmailTemplateId == daily!.Id).Select(v => v.Subject).SingleAsync());
    }
}
