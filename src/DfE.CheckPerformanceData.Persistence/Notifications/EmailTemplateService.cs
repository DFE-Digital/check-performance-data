using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// The email template CMS.
//
// Notify templates cannot be created or edited through its API — read and preview only — so the
// words live here and Notify holds one thin generic template with ((subject)) and ((body))
// placeholders. That is what makes an administrator-owned template CMS possible at all.
//
// Rendering itself — placeholder matching, escaping, link checking — lives in
// EmailTemplateRenderer, pure and trigger-aware, so it is unit-testable without Postgres. This
// class is the database boundary around it: loading versions, saving drafts, and enforcing the
// publish invariant (at most one live version) at the database as well as in the transaction that
// sets it.
public sealed class EmailTemplateService : IEmailTemplateService
{
    private readonly IPortalDbContext _dbContext;
    private readonly string? _linkBaseUrl;

    // notifySettings is optional so existing `new EmailTemplateService(ctx)` test constructions
    // still compile; both hosts resolve IOptions<NotifySettings> through DI in practice.
    public EmailTemplateService(IPortalDbContext dbContext, IOptions<NotifySettings>? notifySettings = null)
    {
        _dbContext = dbContext;
        _linkBaseUrl = notifySettings?.Value.LinkBaseUrl;
    }

    public async Task<IReadOnlyList<EmailTemplateSummary>> GetAllAsync(
        CancellationToken cancellationToken = default)
    {
        var rows = await _dbContext.EmailTemplates
            .Select(t => new
            {
                t.Id, t.Key, t.Name, t.Description, t.Trigger,
                Published = t.Versions.Where(v => v.IsPublished).Select(v => (int?)v.VersionId).FirstOrDefault(),
                Latest = t.Versions.Max(v => (int?)v.VersionId)
            })
            .ToListAsync(cancellationToken);

        return rows
            .Select(r => new EmailTemplateSummary
            {
                Id = r.Id, Key = r.Key, Name = r.Name, Description = r.Description, Trigger = r.Trigger,
                PublishedVersion = r.Published,
                LatestVersion = r.Latest ?? 0
            })
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<EmailTemplateSummary?> GetByKeyAsync(
        string key, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var normalised = key.Trim().ToLowerInvariant();
        var all = await GetAllAsync(cancellationToken);
        return all.SingleOrDefault(t => t.Key == normalised);
    }

    public async Task<EmailTemplateDetail?> GetDetailAsync(
        Guid templateId, CancellationToken cancellationToken = default)
    {
        var template = await _dbContext.EmailTemplates
            .Where(t => t.Id == templateId)
            .Select(t => new
            {
                t.Id, t.Key, t.Name, t.Description, t.Trigger,
                Published = t.Versions.Where(v => v.IsPublished).Select(v => (int?)v.VersionId).FirstOrDefault(),
                Latest = t.Versions.Max(v => (int?)v.VersionId)
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (template is null) return null;

        var versions = await _dbContext.EmailTemplateVersions
            .Where(v => v.EmailTemplateId == templateId)
            .OrderByDescending(v => v.VersionId)
            .ToListAsync(cancellationToken);

        var published = versions.FirstOrDefault(v => v.IsPublished);
        // Newest version, only when it is unpublished — reads as a draft without creating one.
        var newest = versions.FirstOrDefault();
        var draft = newest is { IsPublished: false } ? newest : null;

        return new EmailTemplateDetail
        {
            Summary = new EmailTemplateSummary
            {
                Id = template.Id, Key = template.Key, Name = template.Name,
                Description = template.Description, Trigger = template.Trigger,
                PublishedVersion = template.Published, LatestVersion = template.Latest ?? 0
            },
            Draft = draft is null ? null : Map(draft),
            Published = published is null ? null : Map(published)
        };
    }

    public async Task<IReadOnlyList<EmailTemplateVersionDto>> GetVersionsAsync(
        Guid templateId, CancellationToken cancellationToken = default)
    {
        var rows = await _dbContext.EmailTemplateVersions
            .Where(v => v.EmailTemplateId == templateId)
            .OrderByDescending(v => v.VersionId)
            .ToListAsync(cancellationToken);

        return rows.Select(Map).ToList();
    }

    public async Task<EmailTemplateVersionDto?> GetVersionAsync(
        Guid templateId, int versionId, CancellationToken cancellationToken = default)
    {
        var version = await _dbContext.EmailTemplateVersions
            .SingleOrDefaultAsync(
                v => v.EmailTemplateId == templateId && v.VersionId == versionId, cancellationToken);

        return version is null ? null : Map(version);
    }

    public async Task<EmailTemplateVersionDto?> GetOrCreateDraftAsync(
        Guid templateId, string? userId, CancellationToken cancellationToken = default)
    {
        if (!await _dbContext.EmailTemplates.AnyAsync(t => t.Id == templateId, cancellationToken))
            return null;

        var draft = await CurrentDraftAsync(templateId, cancellationToken);
        if (draft is not null) return Map(draft);

        // Nothing unpublished: start a new version from the published words, or from blank if
        // nothing has ever been published. Copying rather than editing in place is the whole point
        // — a keystroke must not change what is being sent right now.
        var published = await _dbContext.EmailTemplateVersions
            .SingleOrDefaultAsync(v => v.EmailTemplateId == templateId && v.IsPublished, cancellationToken);

        var nextVersion = (await _dbContext.EmailTemplateVersions
            .Where(v => v.EmailTemplateId == templateId)
            .MaxAsync(v => (int?)v.VersionId, cancellationToken)) + 1 ?? 1;

        var created = new EmailTemplateVersion
        {
            Id = Guid.NewGuid(),
            EmailTemplateId = templateId,
            VersionId = nextVersion,
            IsPublished = false,
            Subject = published?.Subject ?? string.Empty,
            Body = published?.Body ?? string.Empty,
            MinorVersion = 0,
            CreatedAtUtc = DateTime.UtcNow,
            CreatedBy = userId
        };

        _dbContext.EmailTemplateVersions.Add(created);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return Map(created);
    }

    public async Task SaveDraftAsync(
        Guid templateId, string subject, string body, string? userId,
        CancellationToken cancellationToken = default)
    {
        var draft = await CurrentDraftAsync(templateId, cancellationToken);
        if (draft is null)
        {
            await GetOrCreateDraftAsync(templateId, userId, cancellationToken);
            draft = await CurrentDraftAsync(templateId, cancellationToken);
            if (draft is null) return;
        }

        draft.Subject = subject ?? string.Empty;
        draft.Body = body ?? string.Empty;
        // CreatedBy stays whoever started this version; UpdatedBy records the most recent saver.
        draft.MinorVersion += 1;
        draft.UpdatedAtUtc = DateTime.UtcNow;
        draft.UpdatedBy = userId;

        var template = await _dbContext.EmailTemplates.SingleAsync(t => t.Id == templateId, cancellationToken);
        template.UpdatedAtUtc = DateTime.UtcNow;
        template.UpdatedBy = userId;

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<TemplatePublishOutcome> PublishDraftAsync(
        Guid templateId, string? userId, CancellationToken cancellationToken = default)
    {
        var draft = await CurrentDraftAsync(templateId, cancellationToken);
        // Nothing to publish is not an error: two clicks on the button, or two administrators
        // pressing it at once, should leave the same state as one.
        if (draft is null) return new TemplatePublishOutcome { Status = TemplatePublishStatus.NothingToPublish };

        var trigger = await _dbContext.EmailTemplates
            .Where(t => t.Id == templateId).Select(t => t.Trigger).SingleAsync(cancellationToken);

        // Validated here too, not only in the controller: a crafted POST that skipped the form must
        // not be able to publish an invalid template.
        var errors = EmailTemplateValidator.Validate(trigger, draft.Subject, draft.Body, forPublish: true);
        if (errors.Count > 0)
        {
            return new TemplatePublishOutcome { Status = TemplatePublishStatus.Invalid, Errors = errors };
        }

        await _dbContext.ExecuteInTransactionAsync(async () =>
        {
            // Unpublish first. The partial unique index permits only one published row per
            // template, so setting the new one before clearing the old would violate it.
            var current = await _dbContext.EmailTemplateVersions
                .Where(v => v.EmailTemplateId == templateId && v.IsPublished)
                .ToListAsync(cancellationToken);

            foreach (var version in current) version.IsPublished = false;
            await _dbContext.SaveChangesAsync(cancellationToken);

            draft.IsPublished = true;
            draft.PublishedAtUtc = DateTime.UtcNow;
            draft.PublishedBy = userId;
            draft.MinorVersion = 0;
            await _dbContext.SaveChangesAsync(cancellationToken);
        }, cancellationToken);

        return new TemplatePublishOutcome { Status = TemplatePublishStatus.Published, VersionId = draft.VersionId };
    }

    public async Task<Guid> CreateAsync(
        string name, string? description, string trigger, string? userId,
        CancellationToken cancellationToken = default)
    {
        var definition = EmailTemplateCatalogue.ForTrigger(trigger)
            ?? throw new ArgumentException($"'{trigger}' is not a known trigger.", nameof(trigger));

        var key = await UniqueKeyAsync(Slugify(name), cancellationToken);
        var now = DateTime.UtcNow;

        var template = new EmailTemplate
        {
            Id = Guid.NewGuid(),
            Key = key,
            Name = name,
            Description = description,
            // ForTrigger matches case-insensitively; storing its canonical value rather than
            // whatever casing was passed in keeps every later exact-match comparison working.
            Trigger = definition.Trigger,
            CreatedAtUtc = now,
            CreatedBy = userId,
            UpdatedAtUtc = now,
            UpdatedBy = userId
        };

        _dbContext.EmailTemplates.Add(template);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return template.Id;
    }

    public async Task<bool> UpdateDetailsAsync(
        Guid templateId, string name, string? description, string? userId,
        CancellationToken cancellationToken = default)
    {
        var template = await _dbContext.EmailTemplates
            .SingleOrDefaultAsync(t => t.Id == templateId, cancellationToken);
        if (template is null) return false;

        // Key and trigger are immutable: code refers to the key, and changing the trigger would
        // invalidate placeholders already typed into the words.
        template.Name = name;
        template.Description = description;
        template.UpdatedAtUtc = DateTime.UtcNow;
        template.UpdatedBy = userId;

        await _dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<int> EnsureSystemTemplatesAsync(CancellationToken cancellationToken = default) =>
        await EnsureSystemTemplatesAsync(EmailTemplateCatalogue.SystemTemplates, cancellationToken);

    // Internal overload so the seeding behaviour can be tested against unique keys without
    // colliding with other test classes' own "page-changed" rows.
    internal async Task<int> EnsureSystemTemplatesAsync(
        IReadOnlyList<SystemEmailTemplate> systemTemplates, CancellationToken cancellationToken = default)
    {
        var existingKeys = await _dbContext.EmailTemplates
            .Where(t => systemTemplates.Select(s => s.Key).Contains(t.Key))
            .Select(t => t.Key)
            .ToListAsync(cancellationToken);
        var existing = existingKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var created = 0;
        foreach (var system in systemTemplates)
        {
            if (existing.Contains(system.Key)) continue;

            var now = DateTime.UtcNow;
            var templateId = Guid.NewGuid();

            _dbContext.EmailTemplates.Add(new EmailTemplate
            {
                Id = templateId,
                Key = system.Key,
                Name = system.Name,
                Description = system.Description,
                Trigger = system.Trigger,
                CreatedAtUtc = now,
                CreatedBy = "system",
                UpdatedAtUtc = now,
                UpdatedBy = "system"
            });

            _dbContext.EmailTemplateVersions.Add(new EmailTemplateVersion
            {
                Id = Guid.NewGuid(),
                EmailTemplateId = templateId,
                VersionId = 1,
                IsPublished = false,
                Subject = system.DefaultSubject,
                Body = system.DefaultBody,
                MinorVersion = 0,
                CreatedAtUtc = now,
                CreatedBy = "system"
            });

            created++;
        }

        if (created == 0) return 0;

        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation
        })
        {
            // Another replica starting at the same time inserted the same key first — the unique
            // index caught it. The tracked-but-unsaved entries would otherwise poison every later
            // SaveChangesAsync on this (startup-only, short-lived) context, so they are dropped
            // rather than retried: whichever replica won already did the seeding this call wanted.
            _dbContext.ChangeTracker.Clear();
            return 0;
        }

        return created;
    }

    public async Task<RenderedTemplate?> RenderPublishedAsync(
        string key, IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var normalised = key.Trim().ToLowerInvariant();

        var version = await _dbContext.EmailTemplateVersions
            .Where(v => v.IsPublished && v.EmailTemplate.Key == normalised)
            .Select(v => new { v.Subject, v.Body, v.EmailTemplate.Trigger })
            .SingleOrDefaultAsync(cancellationToken);

        return version is null
            ? null
            : EmailTemplateRenderer.Render(version.Trigger, version.Subject, version.Body, values, _linkBaseUrl);
    }

    public async Task<RenderedTemplate?> RenderVersionAsync(
        Guid templateId, int versionId, IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken = default)
    {
        var version = await _dbContext.EmailTemplateVersions
            .Where(v => v.EmailTemplateId == templateId && v.VersionId == versionId)
            .Select(v => new { v.Subject, v.Body, v.EmailTemplate.Trigger })
            .SingleOrDefaultAsync(cancellationToken);

        return version is null
            ? null
            : EmailTemplateRenderer.Render(version.Trigger, version.Subject, version.Body, values, _linkBaseUrl);
    }

    public async Task<RenderedTemplate?> RenderVersionByIdAsync(
        Guid versionId, IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken = default)
    {
        // A single indexed lookup on the primary key. The alternative — walking every template's
        // versions looking for the id — is what the outbox would otherwise have to do on every
        // single recipient.
        var version = await _dbContext.EmailTemplateVersions
            .Where(v => v.Id == versionId)
            .Select(v => new { v.Subject, v.Body, v.EmailTemplate.Trigger })
            .SingleOrDefaultAsync(cancellationToken);

        return version is null
            ? null
            : EmailTemplateRenderer.Render(version.Trigger, version.Subject, version.Body, values, _linkBaseUrl);
    }

    // ── Internals ───────────────────────────────────────────────────────────

    // The draft is the HIGHEST version, and only when that version is unpublished.
    //
    // Not "the highest unpublished version": publishing version 2 leaves version 1 unpublished, and
    // that reading would then hand version 1 back as the thing to edit — silently overwriting the
    // superseded words an administrator is relying on for the version history.
    private async Task<EmailTemplateVersion?> CurrentDraftAsync(
        Guid templateId, CancellationToken cancellationToken)
    {
        var newest = await _dbContext.EmailTemplateVersions
            .Where(v => v.EmailTemplateId == templateId)
            .OrderByDescending(v => v.VersionId)
            .FirstOrDefaultAsync(cancellationToken);

        return newest is { IsPublished: false } ? newest : null;
    }

    private async Task<string> UniqueKeyAsync(string baseSlug, CancellationToken cancellationToken)
    {
        var candidate = baseSlug;
        var suffix = 1;
        while (await _dbContext.EmailTemplates.AnyAsync(t => t.Key == candidate, cancellationToken))
        {
            suffix++;
            candidate = $"{baseSlug}-{suffix}";
        }

        return candidate;
    }

    private static string Slugify(string name)
    {
        var lowered = (name ?? string.Empty).Trim().ToLowerInvariant();
        var slug = System.Text.RegularExpressions.Regex.Replace(lowered, @"[^a-z0-9]+", "-").Trim('-');
        if (slug.Length > 60) slug = slug[..60].Trim('-');
        return string.IsNullOrEmpty(slug) ? "template" : slug;
    }

    private static EmailTemplateVersionDto Map(EmailTemplateVersion v) => new()
    {
        Id = v.Id,
        VersionId = v.VersionId,
        IsPublished = v.IsPublished,
        Subject = v.Subject,
        Body = v.Body,
        MinorVersion = v.MinorVersion,
        CreatedAtUtc = v.CreatedAtUtc,
        CreatedBy = v.CreatedBy,
        UpdatedAtUtc = v.UpdatedAtUtc,
        UpdatedBy = v.UpdatedBy,
        PublishedAtUtc = v.PublishedAtUtc,
        PublishedBy = v.PublishedBy
    };
}
