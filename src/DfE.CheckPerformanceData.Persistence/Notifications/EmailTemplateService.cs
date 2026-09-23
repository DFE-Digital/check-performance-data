using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// The email template CMS.
//
// Notify templates cannot be created or edited through its API — read and preview only — so the
// words live here and Notify holds one thin generic template with ((subject)) and ((body))
// placeholders. That is what makes an administrator-owned template CMS possible at all, and it is
// also why interpolated values are escaped on the way in: Notify renders Markdown inside
// personalisation values, so an unescaped page title could carry a link.
public sealed partial class EmailTemplateService : IEmailTemplateService
{
    // ((name)) — Notify's own placeholder syntax, reused here so what an administrator types in our
    // editor looks like what they would type in Notify's.
    [GeneratedRegex(@"\(\(\s*([^()]+?)\s*\)\)", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderPattern();

    private readonly IPortalDbContext _dbContext;

    public EmailTemplateService(IPortalDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<IReadOnlyList<EmailTemplateSummary>> GetAllAsync(
        CancellationToken cancellationToken = default)
    {
        var rows = await _dbContext.EmailTemplates
            .Select(t => new
            {
                t.Id, t.Key, t.Name, t.Description,
                Published = t.Versions.Where(v => v.IsPublished).Select(v => (int?)v.VersionId).FirstOrDefault(),
                Latest = t.Versions.Max(v => (int?)v.VersionId)
            })
            .ToListAsync(cancellationToken);

        return rows
            .Select(r => new EmailTemplateSummary
            {
                Id = r.Id, Key = r.Key, Name = r.Name, Description = r.Description,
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

    public async Task<IReadOnlyList<EmailTemplateVersionDto>> GetVersionsAsync(
        Guid templateId, CancellationToken cancellationToken = default)
    {
        var rows = await _dbContext.EmailTemplateVersions
            .Where(v => v.EmailTemplateId == templateId)
            .OrderByDescending(v => v.VersionId)
            .ToListAsync(cancellationToken);

        return rows.Select(Map).ToList();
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
        draft.CreatedBy = userId ?? draft.CreatedBy;

        var template = await _dbContext.EmailTemplates.SingleAsync(t => t.Id == templateId, cancellationToken);
        template.UpdatedAtUtc = DateTime.UtcNow;
        template.UpdatedBy = userId;

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task PublishDraftAsync(
        Guid templateId, string? userId, CancellationToken cancellationToken = default)
    {
        var draft = await CurrentDraftAsync(templateId, cancellationToken);
        // Nothing to publish is not an error: two clicks on the button, or two administrators
        // pressing it at once, should leave the same state as one.
        if (draft is null) return;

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
            await _dbContext.SaveChangesAsync(cancellationToken);
        }, cancellationToken);
    }

    public async Task<RenderedTemplate?> RenderPublishedAsync(
        string key, IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var normalised = key.Trim().ToLowerInvariant();

        var version = await _dbContext.EmailTemplateVersions
            .SingleOrDefaultAsync(
                v => v.IsPublished && v.EmailTemplate.Key == normalised, cancellationToken);

        return version is null ? null : Render(version, values);
    }

    public async Task<RenderedTemplate?> RenderVersionAsync(
        Guid templateId, int versionId, IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken = default)
    {
        var version = await _dbContext.EmailTemplateVersions
            .SingleOrDefaultAsync(
                v => v.EmailTemplateId == templateId && v.VersionId == versionId, cancellationToken);

        return version is null ? null : Render(version, values);
    }

    public async Task<RenderedTemplate?> RenderVersionByIdAsync(
        Guid versionId, IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken = default)
    {
        // A single indexed lookup on the primary key. The alternative — walking every template's
        // versions looking for the id — is what the outbox would otherwise have to do on every
        // single recipient.
        var version = await _dbContext.EmailTemplateVersions
            .SingleOrDefaultAsync(v => v.Id == versionId, cancellationToken);

        return version is null ? null : Render(version, values);
    }

    public IReadOnlyList<string> FindUnknownPlaceholders(
        string subject, string body, IReadOnlyCollection<string> availableNames)
    {
        var known = availableNames.ToHashSet(StringComparer.OrdinalIgnoreCase);

        return PlaceholderPattern()
            .Matches($"{subject}\n{body}")
            .Select(m => m.Groups[1].Value.Trim())
            .Where(name => !known.Contains(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();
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

    private static RenderedTemplate Render(
        EmailTemplateVersion version, IReadOnlyDictionary<string, string?> values) =>
        new()
        {
            Subject = Interpolate(version.Subject, values),
            Body = Interpolate(version.Body, values)
        };

    // Every interpolated value is escaped. The body is deliberately Markdown — an administrator
    // writes headings and links on purpose — but the values dropped into it are not, and Notify
    // renders Markdown inside personalisation. An unescaped page title could otherwise carry a link
    // pointing anywhere, inside an email from a gov.uk domain.
    //
    // A placeholder nothing supplies renders as empty rather than being left as ((name)). Notify
    // would reject the whole send for a genuinely missing placeholder in its own template, but this
    // interpolation is ours, and a stray "((page title))" visible in a real email is worse than a
    // gap.
    private static string Interpolate(string text, IReadOnlyDictionary<string, string?> values)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;

        return PlaceholderPattern().Replace(text, match =>
        {
            var name = match.Groups[1].Value.Trim();
            var found = values.FirstOrDefault(
                pair => string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase));
            return NotifyMarkdownEscaper.Escape(found.Value);
        });
    }

    private static EmailTemplateVersionDto Map(EmailTemplateVersion v) => new()
    {
        Id = v.Id,
        VersionId = v.VersionId,
        IsPublished = v.IsPublished,
        Subject = v.Subject,
        Body = v.Body,
        CreatedAtUtc = v.CreatedAtUtc,
        CreatedBy = v.CreatedBy,
        PublishedAtUtc = v.PublishedAtUtc,
        PublishedBy = v.PublishedBy
    };
}
