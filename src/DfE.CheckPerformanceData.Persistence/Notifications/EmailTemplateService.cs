using System.Globalization;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.PageTree;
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
// class is the database boundary around it: loading versions, saving drafts, and resolving which
// version is live from each version's publish window, the same model CMS pages use.
public sealed class EmailTemplateService(
    IPortalDbContext dbContext,
    IOptions<NotifySettings>? notifySettings = null,
    TimeProvider? timeProvider = null) : IEmailTemplateService
{
    private readonly string? _linkBaseUrl = notifySettings?.Value.LinkBaseUrl;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    // Truncated to Postgres's microsecond precision so a value this class sets and then compares
    // against a row a lock caller re-reads from the database (LockVersionAsync's reload) can never
    // disagree over ticks finer than the column itself can store.
    private DateTime Now => TruncateToMicroseconds(_timeProvider.GetUtcNow().UtcDateTime);

    private static DateTime TruncateToMicroseconds(DateTime value) =>
        new(value.Ticks - (value.Ticks % (TimeSpan.TicksPerMillisecond / 1000)), value.Kind);

    public async Task<IReadOnlyList<EmailTemplateSummary>> GetAllAsync(
        CancellationToken cancellationToken = default)
    {
        var templates = await Filtered(TemplateListFilter.Active)
            .Select(t => new { t.Id, t.Key, t.Name, t.Description, t.Trigger })
            .ToListAsync(cancellationToken);

        var windows = await EmailTemplateLiveVersions.WindowsAsync(dbContext, null, cancellationToken);
        var now = Now;

        return templates
            .Select(t => Summarise(t.Id, t.Key, t.Name, t.Description, t.Trigger, windows, now))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private IQueryable<EmailTemplate> Filtered(TemplateListFilter filter) => filter switch
    {
        TemplateListFilter.Active => dbContext.EmailTemplates.Where(t => t.ArchivedAtUtc == null),
        TemplateListFilter.Archived => dbContext.EmailTemplates.Where(t => t.ArchivedAtUtc != null),
        _ => dbContext.EmailTemplates
    };

    public async Task<AdminListPage<EmailTemplateSummary>> GetListAsync(
        TemplateListFilter filter, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var rows = await Filtered(filter)
            .OrderBy(t => t.Name.ToLower()).ThenBy(t => t.Id)
            .Select(t => new { t.Id, t.Key, t.Name, t.Description, t.Trigger, t.ArchivedAtUtc, t.ArchivedBy })
            .ToAdminPageAsync(page, pageSize, cancellationToken);

        // The publish windows of the templates on this page only.
        var windows = await EmailTemplateLiveVersions.WindowsAsync(
            dbContext, rows.Items.Select(t => t.Id).ToList(), cancellationToken);
        var now = Now;

        return rows.Select(t => Summarise(t.Id, t.Key, t.Name, t.Description, t.Trigger, windows, now)
            with { ArchivedAtUtc = t.ArchivedAtUtc, ArchivedBy = t.ArchivedBy });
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
        var template = await dbContext.EmailTemplates
            .Where(t => t.Id == templateId)
            .Select(t => new { t.Id, t.Key, t.Name, t.Description, t.Trigger, t.ArchivedAtUtc, t.ArchivedBy })
            .SingleOrDefaultAsync(cancellationToken);
        if (template is null) return null;

        var windowsByTemplate = await EmailTemplateLiveVersions.WindowsAsync(
            dbContext, [templateId], cancellationToken);
        var now = Now;
        var windows = windowsByTemplate.GetValueOrDefault(templateId, []);
        var liveVersionId = EmailTemplateLiveVersions.LiveAt(windows, now);
        var draftVersionId = DraftVersionOf(windows);

        var versions = await dbContext.EmailTemplateVersions
            .Where(v => v.EmailTemplateId == templateId && v.DeletedAtUtc == null)
            .OrderByDescending(v => v.VersionId)
            .ToListAsync(cancellationToken);

        var published = liveVersionId is { } liveId ? versions.SingleOrDefault(v => v.VersionId == liveId) : null;
        var draft = draftVersionId is { } draftId ? versions.SingleOrDefault(v => v.VersionId == draftId) : null;

        return new EmailTemplateDetail
        {
            Summary = Summarise(
                template.Id, template.Key, template.Name, template.Description, template.Trigger,
                windowsByTemplate, now) with { ArchivedAtUtc = template.ArchivedAtUtc, ArchivedBy = template.ArchivedBy },
            Draft = draft is null ? null : Map(draft, isLive: false),
            Published = published is null ? null : Map(published, isLive: true)
        };
    }

    public async Task<IReadOnlyList<EmailTemplateVersionDto>> GetVersionsAsync(
        Guid templateId, CancellationToken cancellationToken = default)
    {
        var rows = await NonDeletedVersions(templateId)
            .OrderByDescending(v => v.VersionId)
            .ToListAsync(cancellationToken);
        if (rows.Count == 0) return [];

        var now = Now;
        var windows = rows.Select(v => new PageVersionWindow(v.VersionId, v.PublishFromUtc, v.PublishToUtc)).ToList();
        return await WithDeleteStateAsync(rows, EmailTemplateLiveVersions.LiveAt(windows, now), now, cancellationToken);
    }

    public async Task<EmailTemplateVersionPage> GetVersionPageAsync(
        Guid templateId, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        // A version's state depends on the other versions. The live version is the pick over every
        // window, and the draft is the highest version. So this reads the window of each version
        // first: three small columns for each row. Then it reads the full rows of one page only.
        // A row thus shows the same state on each page as it does in the full list.
        var windows = (await EmailTemplateLiveVersions.WindowsAsync(dbContext, [templateId], cancellationToken))
            .GetValueOrDefault(templateId, []);
        var now = Now;
        var liveVersionId = EmailTemplateLiveVersions.LiveAt(windows, now);

        // The version number is unique for each template, so it is a full order.
        var paged = await NonDeletedVersions(templateId)
            .OrderByDescending(v => v.VersionId)
            .ToAdminPageAsync(page, pageSize, cancellationToken);
        var rows = await WithDeleteStateAsync(paged.Items, liveVersionId, now, cancellationToken);

        return new EmailTemplateVersionPage(
            new AdminListPage<EmailTemplateVersionDto>(rows, paged.Total, paged.Page, paged.PageSize),
            windows.Count == 0 ? 0 : windows.Max(w => w.VersionId));
    }

    private IQueryable<EmailTemplateVersion> NonDeletedVersions(Guid templateId) =>
        dbContext.EmailTemplateVersions.Where(v => v.EmailTemplateId == templateId && v.DeletedAtUtc == null);

    // Adds whether each version can be deleted, and how many emails used it. Only the given rows are
    // counted, so a page of versions counts the sends of that page only.
    private async Task<List<EmailTemplateVersionDto>> WithDeleteStateAsync(
        IReadOnlyList<EmailTemplateVersion> rows, int? liveVersionId, DateTime now, CancellationToken cancellationToken)
    {
        var versionIds = rows.Select(v => v.Id).ToList();
        var sendCounts = await dbContext.NotificationSends
            .Where(s => s.EmailTemplateVersionId != null && versionIds.Contains(s.EmailTemplateVersionId!.Value))
            .GroupBy(s => s.EmailTemplateVersionId!.Value)
            .Select(g => new { VersionRowId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.VersionRowId, g => g.Count, cancellationToken);

        return rows.Select(v =>
        {
            var isLive = v.VersionId == liveVersionId;
            var sendCount = sendCounts.GetValueOrDefault(v.Id, 0);
            var (canDelete, blockedBy) = DeleteBlock(isLive, v.PublishFromUtc, now, sendCount);

            return Map(v, isLive) with { CanDelete = canDelete, DeleteBlockedBy = blockedBy, SendCount = sendCount };
        }).ToList();
    }

    public async Task<EmailTemplateVersionDto?> GetVersionAsync(
        Guid templateId, int versionId, CancellationToken cancellationToken = default)
    {
        var version = await dbContext.EmailTemplateVersions
            .SingleOrDefaultAsync(
                v => v.EmailTemplateId == templateId && v.VersionId == versionId && v.DeletedAtUtc == null,
                cancellationToken);
        if (version is null) return null;

        var isLive = await IsLiveAsync(templateId, versionId, cancellationToken);
        return Map(version, isLive);
    }

    public Task<EmailTemplateVersionDto?> GetOrCreateDraftAsync(
        Guid templateId, string? userId, CancellationToken cancellationToken = default) =>
        GetOrCreateDraftAsync(templateId, userId, cancellationToken, beforeSave: null);

    // Internal overload so the race between two editors, both starting a draft on the same
    // template at once, can be forced deterministically in a test rather than left to chance —
    // the same shape as EnsureSystemTemplatesAsync's own beforeSave seam.
    internal async Task<EmailTemplateVersionDto?> GetOrCreateDraftAsync(
        Guid templateId, string? userId, CancellationToken cancellationToken, Func<Task>? beforeSave)
    {
        if (!await dbContext.EmailTemplates.AnyAsync(t => t.Id == templateId && t.ArchivedAtUtc == null, cancellationToken))
            return null;

        var draft = await CurrentDraftAsync(templateId, cancellationToken);
        if (draft is not null) return Map(draft, isLive: false);

        if (beforeSave is not null) await beforeSave();

        // Two attempts at most. Every draft creator takes the template row lock, so a unique
        // violation on (template, version) needs a writer that does not, and one retry is enough.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await CreateDraftUnderLockAsync(templateId, userId, cancellationToken);
            }
            catch (DbUpdateException ex) when (attempt == 1 && ex.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation
            })
            {
                dbContext.ChangeTracker.Clear();
            }
        }
    }

    // Under the template row lock, two editors starting a draft at once take turns. The second
    // finds the first one's draft and is handed it, instead of reading the new highest version
    // number and starting a second draft beside it.
    private async Task<EmailTemplateVersionDto?> CreateDraftUnderLockAsync(
        Guid templateId, string? userId, CancellationToken cancellationToken)
    {
        var ownsTransaction = dbContext.Database.CurrentTransaction is null;
        return await dbContext.ExecuteInTransactionAsync(async () =>
        {
            if (ownsTransaction) dbContext.ChangeTracker.Clear();
            await LockTemplateAsync(templateId, cancellationToken);

            if (!await dbContext.EmailTemplates.AnyAsync(t => t.Id == templateId && t.ArchivedAtUtc == null, cancellationToken))
                return null;

            var current = await CurrentDraftAsync(templateId, cancellationToken);
            if (current is not null) return Map(current, isLive: false);

            // Nothing unpublished: start a new version from the newest non-deleted version's words
            // (whatever its state), or from blank if there is no such version. Copying rather than
            // editing in place is the whole point — a keystroke must not change what is being sent now.
            var newest = await dbContext.EmailTemplateVersions
                .Where(v => v.EmailTemplateId == templateId && v.DeletedAtUtc == null)
                .OrderByDescending(v => v.VersionId)
                .FirstOrDefaultAsync(cancellationToken);

            // MAX over every row, deleted included: version numbers are never reused, so a deleted
            // version's number stays retired.
            var nextVersion = (await dbContext.EmailTemplateVersions
                .Where(v => v.EmailTemplateId == templateId)
                .MaxAsync(v => (int?)v.VersionId, cancellationToken)) + 1 ?? 1;

            var created = new EmailTemplateVersion
            {
                Id = Guid.NewGuid(),
                EmailTemplateId = templateId,
                VersionId = nextVersion,
                Subject = newest?.Subject ?? string.Empty,
                Body = newest?.Body ?? string.Empty,
                MinorVersion = 0,
                CreatedAtUtc = Now,
                CreatedBy = userId
            };

            dbContext.EmailTemplateVersions.Add(created);
            await dbContext.SaveChangesAsync(cancellationToken);
            return Map(created, isLive: false);
        }, cancellationToken);
    }

    public Task SaveDraftAsync(
        Guid templateId, string subject, string body, string? userId,
        CancellationToken cancellationToken = default) =>
        SaveDraftAsync(templateId, subject, body, userId, cancellationToken, beforeLock: null);

    // The draft revision a save wrote: its version number and its minor version, which every save
    // moves on by one and a publish sets back to zero.
    private sealed record DraftRevision(int VersionId, int MinorVersion);

    // What one save attempt did: wrote a revision, found the draft saved over since the page was
    // opened, or found nothing to write to.
    private sealed record DraftSave(DraftRevision? Saved, bool Stale = false);

    public Task<TemplatePublishOutcome> SaveAndPublishAsync(
        Guid templateId, string subject, string body, string? userId,
        CancellationToken cancellationToken = default) =>
        SaveAndPublishAsync(templateId, subject, body, userId, cancellationToken, beforePublish: null);

    public Task<TemplatePublishOutcome> SaveAndPublishAsync(
        Guid templateId, string subject, string body, string? userId, TemplateRevision? expectedRevision,
        CancellationToken cancellationToken = default) =>
        SaveAndPublishAsync(templateId, subject, body, userId, cancellationToken, beforePublish: null, expectedRevision);

    public async Task<TemplateSaveStatus> SaveDraftAtRevisionAsync(
        Guid templateId, string subject, string body, string? userId, TemplateRevision? expectedRevision,
        CancellationToken cancellationToken = default)
    {
        var save = await SaveDraftRevisionAsync(
            templateId, subject, body, userId, cancellationToken, beforeLock: null, expectedRevision);
        return save.Stale ? TemplateSaveStatus.Stale
            : save.Saved is null ? TemplateSaveStatus.NotFound
            : TemplateSaveStatus.Saved;
    }

    // Internal overload so a test can let another editor save between this save and this publish.
    internal async Task<TemplatePublishOutcome> SaveAndPublishAsync(
        Guid templateId, string subject, string body, string? userId,
        CancellationToken cancellationToken, Func<Task>? beforePublish, TemplateRevision? expectedRevision = null)
    {
        var save = await SaveDraftRevisionAsync(
            templateId, subject, body, userId, cancellationToken, beforeLock: null, expectedRevision);
        if (save.Stale)
        {
            return new TemplatePublishOutcome
            {
                Status = TemplatePublishStatus.Invalid,
                Errors = [new TemplateValidationError("Body", TemplateRevisionMessages.StaleSave)]
            };
        }

        var saved = save.Saved;
        if (saved is null) return new TemplatePublishOutcome { Status = TemplatePublishStatus.NothingToPublish };

        if (beforePublish is not null) await beforePublish();

        // Publishes the revision this call saved and nothing else. If another editor saved or
        // published the draft in between, the words are no longer the ones this editor checked,
        // so the publish is refused and the editor sees the error on the edit page.
        var outcome = await ScheduleCoreAsync(
            templateId, saved.VersionId, fromUtc: null, toUtc: null, userId, cancellationToken,
            expectedMinorVersion: saved.MinorVersion, requireUndated: true);

        return outcome.Status switch
        {
            TemplateScheduleStatus.Scheduled =>
                new TemplatePublishOutcome { Status = TemplatePublishStatus.Published, VersionId = saved.VersionId },
            TemplateScheduleStatus.Invalid =>
                new TemplatePublishOutcome { Status = TemplatePublishStatus.Invalid, Errors = outcome.Errors },
            _ => new TemplatePublishOutcome { Status = TemplatePublishStatus.NothingToPublish }
        };
    }

    // Internal overload so a test can hold this call between finding the draft and locking it,
    // forcing the interleaving where another administrator publishes that draft in the gap.
    internal async Task SaveDraftAsync(
        Guid templateId, string subject, string body, string? userId,
        CancellationToken cancellationToken, Func<Task>? beforeLock) =>
        await SaveDraftRevisionAsync(templateId, subject, body, userId, cancellationToken, beforeLock);

    // True when the locked draft is still the revision the edit page showed. A page that showed
    // the draft needs the same version at the same minor version. A page that showed an older
    // version (the live one, when there was no draft) accepts only a newer draft that nobody has
    // saved into and that was copied from the words the page showed: the version the page showed
    // is unchanged and not deleted, and no other version sits between it and the draft. A publish
    // sets the minor version back to zero, so a page that showed a draft somebody then published
    // is refused too.
    private async Task<bool> IsAtRevisionAsync(
        Guid templateId, EmailTemplateVersion locked, TemplateRevision expected, CancellationToken cancellationToken)
    {
        if (locked.VersionId == expected.VersionId) return locked.MinorVersion == expected.MinorVersion;
        if (locked.VersionId < expected.VersionId || locked.MinorVersion != 0) return false;

        var shown = await dbContext.EmailTemplateVersions.AsNoTracking().AnyAsync(
            v => v.EmailTemplateId == templateId && v.VersionId == expected.VersionId
                 && v.MinorVersion == expected.MinorVersion && v.DeletedAtUtc == null,
            cancellationToken);
        if (!shown) return false;

        return !await dbContext.EmailTemplateVersions.AsNoTracking().AnyAsync(
            v => v.EmailTemplateId == templateId && v.VersionId > expected.VersionId
                 && v.VersionId < locked.VersionId && v.DeletedAtUtc == null,
            cancellationToken);
    }

    private async Task<DraftSave> SaveDraftRevisionAsync(
        Guid templateId, string subject, string body, string? userId,
        CancellationToken cancellationToken, Func<Task>? beforeLock, TemplateRevision? expectedRevision = null)
    {
        while (true)
        {
            var draft = await GetOrCreateDraftAsync(templateId, userId, cancellationToken, beforeSave: null);
            if (draft is null) return new DraftSave(null);

            if (beforeLock is not null)
            {
                await beforeLock();
                beforeLock = null;
            }

            // The draft found above may have been published or deleted by another request since.
            // Writing into it then would change words that are already live (and were only ever
            // validated as a draft), so the write happens under the version's row lock and only
            // while the row is still a draft. If it is not, go round again: the next draft is
            // started from the newly live words and these edits land there instead.
            var ownsTransaction = dbContext.Database.CurrentTransaction is null;
            var saved = await dbContext.ExecuteInTransactionAsync(async () =>
            {
                // A retry starts from nothing tracked, so the template row is read again and the
                // rolled-back update is made again.
                if (ownsTransaction) dbContext.ChangeTracker.Clear();
                var locked = await LockVersionAsync(templateId, draft.VersionId, cancellationToken);
                if (locked is not { PublishFromUtc: null, DeletedAtUtc: null }) return (DraftSave?)null;

                // Checked under the version's row lock, so two saves from the same revision take
                // turns and the second sees the first one's minor version.
                if (expectedRevision is { } expected
                    && !await IsAtRevisionAsync(templateId, locked, expected, cancellationToken))
                    return new DraftSave(null, Stale: true);

                locked.Subject = subject ?? string.Empty;
                locked.Body = body ?? string.Empty;
                // CreatedBy stays whoever started this version; UpdatedBy records the most recent saver.
                locked.MinorVersion += 1;
                locked.UpdatedAtUtc = Now;
                locked.UpdatedBy = userId;

                var template = await dbContext.EmailTemplates.SingleAsync(t => t.Id == templateId, cancellationToken);
                template.UpdatedAtUtc = Now;
                template.UpdatedBy = userId;

                await dbContext.SaveChangesAsync(cancellationToken);
                return new DraftSave(new DraftRevision(locked.VersionId, locked.MinorVersion));
            }, cancellationToken);

            if (saved is not null) return saved;
        }
    }

    public Task<TemplatePublishOutcome> PublishDraftAsync(
        Guid templateId, string? userId, CancellationToken cancellationToken = default) =>
        PublishDraftAsync(templateId, userId, cancellationToken, beforeLock: null);

    // Internal overload so a test can hold this call between reading the draft and locking it,
    // forcing the interleaving where a second publish of the same draft commits in that gap.
    internal async Task<TemplatePublishOutcome> PublishDraftAsync(
        Guid templateId, string? userId, CancellationToken cancellationToken, Func<Task>? beforeLock)
    {
        var draft = await CurrentDraftAsync(templateId, cancellationToken);
        // Nothing to publish is not an error: two clicks on the button, or two administrators
        // pressing it at once, should leave the same state as one.
        if (draft is null) return new TemplatePublishOutcome { Status = TemplatePublishStatus.NothingToPublish };

        if (beforeLock is not null) await beforeLock();

        var outcome = await ScheduleVersionAsync(
            templateId, draft.VersionId, fromUtc: null, toUtc: null, userId, cancellationToken);

        return outcome.Status switch
        {
            TemplateScheduleStatus.Scheduled =>
                new TemplatePublishOutcome { Status = TemplatePublishStatus.Published, VersionId = draft.VersionId },
            TemplateScheduleStatus.Invalid =>
                new TemplatePublishOutcome { Status = TemplatePublishStatus.Invalid, Errors = outcome.Errors },
            _ => new TemplatePublishOutcome { Status = TemplatePublishStatus.NothingToPublish }
        };
    }

    public Task<TemplateScheduleOutcome> ScheduleVersionAsync(
        Guid templateId, int versionId, DateTime? fromUtc, DateTime? toUtc, string? userId,
        CancellationToken cancellationToken = default, int? expectedMinorVersion = null) =>
        ScheduleCoreAsync(
            templateId, versionId, fromUtc, toUtc, userId, cancellationToken, expectedMinorVersion,
            requireUndated: false);

    // requireUndated is for save-and-publish, which only ever publishes the draft it just saved: a
    // version that already has a start date is not that draft. The schedule page edits versions that
    // do have dates, so it checks the minor version alone.
    private async Task<TemplateScheduleOutcome> ScheduleCoreAsync(
        Guid templateId, int versionId, DateTime? fromUtc, DateTime? toUtc, string? userId,
        CancellationToken cancellationToken, int? expectedMinorVersion, bool requireUndated)
    {
        var ownsTransaction = dbContext.Database.CurrentTransaction is null;
        return await dbContext.ExecuteInTransactionAsync(async () =>
        {
            if (ownsTransaction) dbContext.ChangeTracker.Clear();

            var version = await LockVersionAsync(templateId, versionId, cancellationToken);
            if (version is null || version.DeletedAtUtc is not null)
            {
                return new TemplateScheduleOutcome { Status = TemplateScheduleStatus.NotFound };
            }

            if (expectedMinorVersion is { } expected
                && (version.MinorVersion != expected || (requireUndated && version.PublishFromUtc is not null)))
            {
                return new TemplateScheduleOutcome
                {
                    Status = TemplateScheduleStatus.Invalid,
                    Errors = [new TemplateValidationError("Body", TemplateRevisionMessages.ChangedWhilePublishing)]
                };
            }

            var trigger = await dbContext.EmailTemplates
                .Where(t => t.Id == templateId).Select(t => t.Trigger).SingleAsync(cancellationToken);
            var errors = EmailTemplateValidator.Validate(trigger, version.Subject, version.Body, forPublish: true);
            if (errors.Count > 0)
            {
                return new TemplateScheduleOutcome { Status = TemplateScheduleStatus.Invalid, Errors = errors };
            }

            var now = Now;
            var isLive = await IsLiveAsync(templateId, versionId, cancellationToken);
            var startIsNow = fromUtc is null;
            var from = fromUtc ?? now;

            if (isLive && startIsNow && toUtc == version.PublishToUtc)
            {
                // Already live with nothing asked to change: two clicks on Publish now, or two
                // administrators publishing the same draft at once, must both land here rather
                // than one of them failing the "you cannot move an already-live start" check
                // against a start value computed moments after the other request's.
                return new TemplateScheduleOutcome { Status = TemplateScheduleStatus.NoChange };
            }

            if (!startIsNow
                && version.PublishFromUtc == TruncateToMicroseconds(from)
                && version.PublishToUtc == (toUtc is { } end ? TruncateToMicroseconds(end) : null))
            {
                // The same future window again (a double click, or two administrators): nothing
                // changes, so no second "scheduled" row goes into the history.
                return new TemplateScheduleOutcome { Status = TemplateScheduleStatus.NoChange };
            }

            var windowErrors = EmailTemplateWindowRules.Validate(
                from, toUtc, now, isLive, version.PublishFromUtc, startIsNow);
            if (windowErrors.Count > 0)
            {
                return new TemplateScheduleOutcome { Status = TemplateScheduleStatus.Invalid, Errors = windowErrors };
            }

            version.PublishFromUtc = from;
            version.PublishToUtc = toUtc;
            version.PublishedAtUtc = now;
            version.PublishedBy = userId;
            version.MinorVersion = 0;
            AddEvent(
                templateId,
                startIsNow && !isLive ? EmailTemplateEventActions.VersionPublished : EmailTemplateEventActions.VersionScheduled,
                versionId.ToString(CultureInfo.InvariantCulture), userId);
            await dbContext.SaveChangesAsync(cancellationToken);

            return new TemplateScheduleOutcome { Status = TemplateScheduleStatus.Scheduled };
        }, cancellationToken);
    }

    public async Task<TemplateScheduleOutcome> CancelScheduleAsync(
        Guid templateId, int versionId, string? userId, CancellationToken cancellationToken = default) =>
        await dbContext.ExecuteInTransactionAsync(async () =>
        {
            var version = await LockVersionAsync(templateId, versionId, cancellationToken);
            if (version is null || version.DeletedAtUtc is not null)
            {
                return new TemplateScheduleOutcome { Status = TemplateScheduleStatus.NotFound };
            }

            if (version.PublishFromUtc is null || version.PublishFromUtc.Value <= Now)
            {
                return new TemplateScheduleOutcome
                {
                    Status = TemplateScheduleStatus.Invalid,
                    Errors = [new TemplateValidationError(
                        "StartAt", "This schedule cannot be cancelled because it has already started")]
                };
            }

            version.PublishFromUtc = null;
            version.PublishToUtc = null;
            AddEvent(templateId, EmailTemplateEventActions.VersionUnscheduled, versionId.ToString(CultureInfo.InvariantCulture), userId);
            await dbContext.SaveChangesAsync(cancellationToken);

            return new TemplateScheduleOutcome { Status = TemplateScheduleStatus.Scheduled };
        }, cancellationToken);

    public async Task<TemplateVersionDeleteOutcome> CheckDeleteAsync(
        Guid templateId, int versionId, CancellationToken cancellationToken = default)
    {
        var version = await dbContext.EmailTemplateVersions
            .SingleOrDefaultAsync(v => v.EmailTemplateId == templateId && v.VersionId == versionId, cancellationToken);
        if (version is null || version.DeletedAtUtc is not null)
        {
            return new TemplateVersionDeleteOutcome { Status = TemplateVersionDeleteStatus.NotFound };
        }

        var isLive = await IsLiveAsync(templateId, versionId, cancellationToken);
        var sendCount = await dbContext.NotificationSends
            .CountAsync(s => s.EmailTemplateVersionId == version.Id, cancellationToken);

        return EvaluateDelete(version, isLive, sendCount);
    }

    public async Task<TemplateVersionDeleteOutcome> DeleteVersionAsync(
        Guid templateId, int versionId, string? userId, CancellationToken cancellationToken = default) =>
        await dbContext.ExecuteInTransactionAsync(async () =>
        {
            var version = await LockVersionAsync(templateId, versionId, cancellationToken);
            if (version is null || version.DeletedAtUtc is not null)
            {
                return new TemplateVersionDeleteOutcome { Status = TemplateVersionDeleteStatus.NotFound };
            }

            var isLive = await IsLiveAsync(templateId, versionId, cancellationToken);
            var sendCount = await dbContext.NotificationSends
                .CountAsync(s => s.EmailTemplateVersionId == version.Id, cancellationToken);

            var outcome = EvaluateDelete(version, isLive, sendCount);
            if (outcome.Status != TemplateVersionDeleteStatus.Deleted) return outcome;

            version.DeletedAtUtc = Now;
            version.DeletedBy = userId;
            AddEvent(templateId, EmailTemplateEventActions.VersionDeleted, versionId.ToString(CultureInfo.InvariantCulture), userId);
            await dbContext.SaveChangesAsync(cancellationToken);

            return outcome;
        }, cancellationToken);

    // The service does not trust the form: a bad name or description is a caller bug here.
    private void RequireValidDetails(string? name, string? description)
    {
        if (ValidateDetails(name, description) is { Count: > 0 } errors)
        {
            throw new ArgumentException(errors[0].Message, errors[0].Field.ToLowerInvariant());
        }
    }

    public DateTime GetNowUtc() => _timeProvider.GetUtcNow().UtcDateTime;

    public async Task<TemplateScheduleContext> GetScheduleContextAsync(
        Guid templateId, EmailTemplateVersionDto version, DateTime? proposedEndUtc,
        CancellationToken cancellationToken = default)
    {
        var now = GetNowUtc();
        var canCancel = !version.IsLive && version.PublishFromUtc is { } from && from > now;

        string? warning = null;
        if (version.IsLive && proposedEndUtc is { } endUtc)
        {
            // The version's end is replaced by the one being considered, then the public resolver
            // says what would be in use at that instant.
            var versions = await GetVersionsAsync(templateId, cancellationToken);
            var windows = versions
                .Select(v => new PageVersionWindow(
                    v.VersionId, v.PublishFromUtc, v.VersionId == version.VersionId ? endUtc : v.PublishToUtc))
                .ToList();
            if (LiveVersionResolver.Resolve(windows, endUtc) is null)
            {
                warning = "No other version will be used after this one stops. Emails that use this template will not be sent until you publish or schedule another version.";
            }
        }

        return new TemplateScheduleContext(now, canCancel, warning);
    }

    public IReadOnlyList<TemplateValidationError> ValidateDetails(string? name, string? description) =>
        EmailTemplateDetailsRules.Validate(name, description);

    public async Task<Guid> CreateAsync(
        string name, string? description, string trigger, string? userId,
        CancellationToken cancellationToken = default)
    {
        RequireValidDetails(name, description);
        var definition = EmailTemplateCatalogue.ForTrigger(trigger)
            ?? throw new ArgumentException($"'{trigger}' is not a known trigger.", nameof(trigger));

        // Two creates with the same name can pick the same free key at once. The unique index
        // refuses the second, which then rejects its refused rows and picks the next free key.
        for (var attempt = 1; ; attempt++)
        {
            var key = await UniqueKeyAsync(Slugify(name), cancellationToken);
            try
            {
                return await InsertTemplateAsync(name, description, definition.Trigger, key, userId, cancellationToken);
            }
            catch (DbUpdateException ex) when (attempt < 3 && ex.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "ux_email_templates_key"
            })
            {
                dbContext.ChangeTracker.RejectPendingChanges();
            }
        }
    }

    private async Task<Guid> InsertTemplateAsync(
        string name, string? description, string trigger, string key, string? userId,
        CancellationToken cancellationToken)
    {
        var now = Now;

        var template = new EmailTemplate
        {
            Id = Guid.NewGuid(),
            Key = key,
            Name = name,
            Description = description,
            // ForTrigger matches case-insensitively; storing its canonical value rather than
            // whatever casing was passed in keeps every later exact-match comparison working.
            Trigger = trigger,
            CreatedAtUtc = now,
            CreatedBy = userId,
            UpdatedAtUtc = now,
            UpdatedBy = userId
        };

        dbContext.EmailTemplates.Add(template);
        AddEvent(template.Id, EmailTemplateEventActions.Created, null, userId, now);
        await dbContext.SaveChangesAsync(cancellationToken);
        return template.Id;
    }

    public Task<uint> GetRowVersionAsync(Guid templateId, CancellationToken cancellationToken = default) =>
        dbContext.EmailTemplates.Where(t => t.Id == templateId)
            .Select(t => EF.Property<uint>(t, RowVersion.Column)).SingleOrDefaultAsync(cancellationToken);

    public async Task<bool> UpdateDetailsAsync(
        Guid templateId, string name, string? description, string? userId,
        uint? expectedVersion = null, CancellationToken cancellationToken = default)
    {
        RequireValidDetails(name, description);
        var template = await dbContext.EmailTemplates
            .SingleOrDefaultAsync(t => t.Id == templateId && t.ArchivedAtUtc == null, cancellationToken);
        if (template is null) return false;
        RowVersion.Expect(dbContext, template, expectedVersion);

        // Key and trigger are immutable: code refers to the key, and changing the trigger would
        // invalidate placeholders already typed into the words.
        var oldName = template.Name;
        var descriptionChanged = (template.Description ?? string.Empty) != (description ?? string.Empty);
        template.Name = name;
        template.Description = description;
        template.UpdatedAtUtc = Now;
        template.UpdatedBy = userId;

        if (oldName != name)
        {
            AddEvent(templateId, EmailTemplateEventActions.NameChanged, $"from '{oldName}' to '{name}'", userId);
        }

        if (descriptionChanged)
        {
            AddEvent(templateId, EmailTemplateEventActions.DescriptionChanged, null, userId);
        }

        await RowVersion.SaveAsync(dbContext, cancellationToken);
        return true;
    }

    public async Task<TemplateArchiveOutcome> CheckTemplateArchiveAsync(
        Guid templateId, CancellationToken cancellationToken = default)
    {
        var template = await dbContext.EmailTemplates
            .Where(t => t.Id == templateId && t.ArchivedAtUtc == null)
            .Select(t => new { t.Key })
            .SingleOrDefaultAsync(cancellationToken);
        if (template is null) return new TemplateArchiveOutcome { Status = TemplateArchiveStatus.NotFound };

        var ruleNames = await dbContext.NotificationRules
            .Where(r => r.EmailTemplateKey == template.Key)
            .OrderBy(r => r.Name)
            .Select(r => r.Name)
            .ToListAsync(cancellationToken);

        var reasons = EmailTemplateArchiveRules.Reasons(template.Key, ruleNames);
        return new TemplateArchiveOutcome
        {
            Status = reasons.Count == 0 ? TemplateArchiveStatus.Allowed : TemplateArchiveStatus.Refused,
            Reasons = reasons
        };
    }

    public async Task<TemplateArchiveOutcome> ArchiveTemplateAsync(
        Guid templateId, string? userId, CancellationToken cancellationToken = default)
    {
        var ownsTransaction = dbContext.Database.CurrentTransaction is null;
        return await dbContext.ExecuteInTransactionAsync(async () =>
        {
            // A retry runs this again on the same context: start from nothing tracked, or the
            // history row the failed attempt added is saved twice.
            if (ownsTransaction) dbContext.ChangeTracker.Clear();

            // The template row lock is the one every version change takes first, so a schedule,
            // a save or a draft cannot land on a template while it is being archived.
            await LockTemplateAsync(templateId, cancellationToken);

            // The server decides, never the page: the rules are re-run here, inside the transaction.
            var check = await CheckTemplateArchiveAsync(templateId, cancellationToken);
            if (check.Status != TemplateArchiveStatus.Allowed) return check;

            var template = await dbContext.EmailTemplates.SingleAsync(t => t.Id == templateId, cancellationToken);
            template.ArchivedAtUtc = Now;
            template.ArchivedBy = userId;
            AddEvent(templateId, EmailTemplateEventActions.Archived, null, userId);
            await dbContext.SaveChangesAsync(cancellationToken);

            return new TemplateArchiveOutcome { Status = TemplateArchiveStatus.Archived };
        }, cancellationToken);
    }


    public async Task<TemplateRestoreOutcome> RestoreTemplateAsync(
        Guid templateId, string? userId, CancellationToken cancellationToken = default)
    {
        var ownsTransaction = dbContext.Database.CurrentTransaction is null;
        return await dbContext.ExecuteInTransactionAsync(async () =>
        {
            // Cleared on a retry: the failed attempt's tracked "restored" row would otherwise hide
            // that the database rolled the restore back, and the retry would do nothing.
            if (ownsTransaction) dbContext.ChangeTracker.Clear();
            await LockTemplateAsync(templateId, cancellationToken);

            var template = await dbContext.EmailTemplates
                .SingleOrDefaultAsync(t => t.Id == templateId, cancellationToken);
            if (template is null) return new TemplateRestoreOutcome { Status = TemplateRestoreStatus.NotFound };
            if (template.ArchivedAtUtc is null)
            {
                return new TemplateRestoreOutcome { Status = TemplateRestoreStatus.AlreadyActive };
            }

            template.ArchivedAtUtc = null;
            template.ArchivedBy = null;
            AddEvent(templateId, EmailTemplateEventActions.Restored, null, userId);
            await dbContext.SaveChangesAsync(cancellationToken);

            return new TemplateRestoreOutcome { Status = TemplateRestoreStatus.Restored };
        }, cancellationToken);
    }

    public Task<AdminListPage<EmailTemplateHistoryEntry>> GetHistoryPageAsync(
        Guid templateId, int page, int pageSize, CancellationToken cancellationToken = default) =>
        dbContext.EmailTemplateEvents
            .AsNoTracking()
            .Where(e => e.EmailTemplateId == templateId)
            // The id breaks a tie between two events at the same instant, so each event is on one page.
            .OrderByDescending(e => e.OccurredAtUtc)
            .ThenByDescending(e => e.Id)
            .Select(e => new EmailTemplateHistoryEntry
            {
                OccurredAtUtc = e.OccurredAtUtc, Actor = e.Actor, Action = e.Action, Detail = e.Detail
            })
            .ToAdminPageAsync(page, pageSize, cancellationToken);

    // Written in the same SaveChanges as the change it describes, so a history line can never exist
    // without its change, and a change can never go unrecorded.
    private void AddEvent(Guid templateId, string action, string? detail, string? actor, DateTime? at = null) =>
        dbContext.EmailTemplateEvents.Add(new EmailTemplateEvent
        {
            Id = Guid.NewGuid(), EmailTemplateId = templateId, OccurredAtUtc = at ?? Now,
            Actor = actor, Action = action, Detail = detail
        });

    public Task<int> GetDeletedVersionCountAsync(Guid templateId, CancellationToken cancellationToken = default) =>
        dbContext.EmailTemplateVersions
            .CountAsync(v => v.EmailTemplateId == templateId && v.DeletedAtUtc != null, cancellationToken);

    public async Task<int> EnsureSystemTemplatesAsync(CancellationToken cancellationToken = default) =>
        await EnsureSystemTemplatesAsync(EmailTemplateCatalogue.SystemTemplates, cancellationToken);

    // Internal overload so the seeding behaviour can be tested against unique keys without
    // colliding with other test classes' own "page-changed" rows, and (the beforeSave hook) so a
    // race between two replicas seeding at once can be forced rather than left probabilistic.
    internal async Task<int> EnsureSystemTemplatesAsync(
        IReadOnlyList<SystemEmailTemplate> systemTemplates, CancellationToken cancellationToken = default,
        Func<Task>? beforeSave = null)
    {
        var existingKeys = await dbContext.EmailTemplates
            .Where(t => systemTemplates.Select(s => s.Key).Contains(t.Key))
            .Select(t => t.Key)
            .ToListAsync(cancellationToken);
        var existing = existingKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var created = 0;
        foreach (var system in systemTemplates)
        {
            if (existing.Contains(system.Key)) continue;

            var now = Now;
            var templateId = Guid.NewGuid();

            dbContext.EmailTemplates.Add(new EmailTemplate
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

            AddEvent(templateId, EmailTemplateEventActions.Created, null, "system", now);

            dbContext.EmailTemplateVersions.Add(new EmailTemplateVersion
            {
                Id = Guid.NewGuid(),
                EmailTemplateId = templateId,
                VersionId = 1,
                PublishFromUtc = now,
                PublishToUtc = null,
                PublishedAtUtc = now,
                PublishedBy = "system",
                Subject = system.DefaultSubject,
                Body = system.DefaultBody,
                MinorVersion = 0,
                CreatedAtUtc = now,
                CreatedBy = "system"
            });

            if (beforeSave is not null) await beforeSave();

            try
            {
                await dbContext.SaveChangesAsync(cancellationToken);
                created++;
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation
            })
            {
                // Another replica starting at the same time inserted this key first. Clear() drops
                // every tracked entry in the context, not only this template's. That is safe here:
                // this runs at startup, saves one template at a time, and the context holds nothing
                // else, so losing this race never costs a different template its own insert.
                dbContext.ChangeTracker.Clear();
            }
        }

        return created;
    }

    public async Task<RenderedTemplate?> RenderPublishedAsync(
        string key, IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var normalised = key.Trim().ToLowerInvariant();

        var template = await dbContext.EmailTemplates
            .Where(t => t.Key == normalised && t.ArchivedAtUtc == null)
            .Select(t => new { t.Id, t.Trigger })
            .SingleOrDefaultAsync(cancellationToken);
        if (template is null) return null;

        var windows = await EmailTemplateLiveVersions.WindowsAsync(dbContext, [template.Id], cancellationToken);
        var liveVersionId = EmailTemplateLiveVersions.LiveAt(windows.GetValueOrDefault(template.Id, []), Now);
        if (liveVersionId is null) return null;

        var version = await dbContext.EmailTemplateVersions
            .Where(v => v.EmailTemplateId == template.Id && v.VersionId == liveVersionId && v.DeletedAtUtc == null)
            .Select(v => new { v.Subject, v.Body })
            .SingleOrDefaultAsync(cancellationToken);

        return version is null
            ? null
            : EmailTemplateRenderer.Render(template.Trigger, version.Subject, version.Body, values, _linkBaseUrl);
    }

    public async Task<RenderedTemplate?> RenderVersionAsync(
        Guid templateId, int versionId, IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken = default)
    {
        var version = await dbContext.EmailTemplateVersions
            .Where(v => v.EmailTemplateId == templateId && v.VersionId == versionId && v.DeletedAtUtc == null)
            .Select(v => new { v.Subject, v.Body, v.EmailTemplate.Trigger })
            .SingleOrDefaultAsync(cancellationToken);

        return version is null
            ? null
            : EmailTemplateRenderer.Render(version.Trigger, version.Subject, version.Body, values, _linkBaseUrl);
    }

    // No deletion filter, deliberately: this is what the outbox uses to render the version a send
    // recorded, and a send has to keep rendering the words it went out with whatever happens to that
    // version afterwards — including a later deletion, which can only ever apply to a version no
    // send has used yet.
    public async Task<RenderedTemplate?> RenderVersionByIdAsync(
        Guid versionId, IReadOnlyDictionary<string, string?> values,
        CancellationToken cancellationToken = default)
    {
        // A single indexed lookup on the primary key. The alternative — walking every template's
        // versions looking for the id — is what the outbox would otherwise have to do on every
        // single recipient.
        var version = await dbContext.EmailTemplateVersions
            .Where(v => v.Id == versionId)
            .Select(v => new { v.Subject, v.Body, v.EmailTemplate.Trigger })
            .SingleOrDefaultAsync(cancellationToken);

        return version is null
            ? null
            : EmailTemplateRenderer.Render(version.Trigger, version.Subject, version.Body, values, _linkBaseUrl);
    }

    // ── Internals ───────────────────────────────────────────────────────────

    private EmailTemplateSummary Summarise(
        Guid id, string key, string name, string? description, string trigger,
        IReadOnlyDictionary<Guid, List<PageVersionWindow>> windowsByTemplate, DateTime now)
    {
        var windows = windowsByTemplate.GetValueOrDefault(id, []);
        var liveVersionId = EmailTemplateLiveVersions.LiveAt(windows, now);
        var draftVersionId = DraftVersionOf(windows);
        var nextScheduled = EmailTemplateLiveVersions.NextScheduled(windows, now);
        var latest = windows.Count == 0 ? 0 : windows.Max(w => w.VersionId);

        return new EmailTemplateSummary
        {
            Id = id, Key = key, Name = name, Description = description, Trigger = trigger,
            PublishedVersion = liveVersionId,
            DraftVersion = draftVersionId,
            LatestVersion = latest,
            NextScheduledVersion = nextScheduled?.VersionId,
            NextScheduledFromUtc = nextScheduled?.PublishFrom
        };
    }

    // The highest non-deleted version, only when THAT version has no dates. Publishing version 2
    // leaves version 1 (and any version below it) without a live window too, and that reading would
    // wrongly hand version 1 back as "the draft" — it is a superseded version, not a draft.
    private static int? DraftVersionOf(IReadOnlyList<PageVersionWindow> windows)
    {
        if (windows.Count == 0) return null;
        var highest = windows.OrderByDescending(w => w.VersionId).First();
        return highest.PublishFrom is null ? highest.VersionId : null;
    }

    private async Task<bool> IsLiveAsync(Guid templateId, int versionId, CancellationToken ct)
    {
        var windows = await EmailTemplateLiveVersions.WindowsAsync(dbContext, [templateId], ct);
        var liveVersionId = EmailTemplateLiveVersions.LiveAt(windows.GetValueOrDefault(templateId, []), Now);
        return liveVersionId == versionId;
    }

    private static (bool CanDelete, TemplateVersionDeleteBlock? Block) DeleteBlock(
        bool isLive, DateTime? publishFromUtc, DateTime now, int sendCount)
    {
        if (isLive) return (false, TemplateVersionDeleteBlock.IsLive);
        if (publishFromUtc is { } from && from > now) return (false, TemplateVersionDeleteBlock.IsScheduled);
        if (sendCount > 0) return (false, TemplateVersionDeleteBlock.UsedBySends);
        return (true, null);
    }

    private TemplateVersionDeleteOutcome EvaluateDelete(EmailTemplateVersion version, bool isLive, int sendCount)
    {
        if (isLive)
        {
            return new TemplateVersionDeleteOutcome
            {
                Status = TemplateVersionDeleteStatus.Refused, Block = TemplateVersionDeleteBlock.IsLive
            };
        }

        if (version.PublishFromUtc is { } from && from > Now)
        {
            return new TemplateVersionDeleteOutcome
            {
                Status = TemplateVersionDeleteStatus.Refused,
                Block = TemplateVersionDeleteBlock.IsScheduled,
                ScheduledFromUtc = from
            };
        }

        if (sendCount > 0)
        {
            return new TemplateVersionDeleteOutcome
            {
                Status = TemplateVersionDeleteStatus.Refused,
                Block = TemplateVersionDeleteBlock.UsedBySends,
                SendCount = sendCount
            };
        }

        return new TemplateVersionDeleteOutcome { Status = TemplateVersionDeleteStatus.Deleted };
    }

    // The draft is the HIGHEST non-deleted version, and only when that version has no dates.
    //
    // Not "the highest undated version": scheduling version 2 leaves version 1 undated-but-
    // superseded once it lapses, and that reading would then hand version 1 back as the thing to
    // edit — silently overwriting the superseded words an administrator is relying on for the
    // version history.
    private async Task<EmailTemplateVersion?> CurrentDraftAsync(
        Guid templateId, CancellationToken cancellationToken)
    {
        var newest = await dbContext.EmailTemplateVersions
            .Where(v => v.EmailTemplateId == templateId && v.DeletedAtUtc == null)
            .OrderByDescending(v => v.VersionId)
            .FirstOrDefaultAsync(cancellationToken);

        return newest is { PublishFromUtc: null } ? newest : null;
    }

    // Locks the row FOR UPDATE before any of scheduling, cancelling or deleting reads or changes it —
    // the one row lock this module's tables ever take on a template version, always taken before any
    // send, recipient or subscriber row (see the lock-order comment on NotificationOutbox). Returns
    // the tracked entity so the caller can mutate and save it within the same transaction.
    private async Task<EmailTemplateVersion?> LockVersionAsync(
        Guid templateId, int versionId, CancellationToken cancellationToken)
    {
        // Template row first, then the version row: the same order archive, restore and draft
        // creation use, so the archived check below cannot go stale before commit.
        await LockTemplateAsync(templateId, cancellationToken);

        var found = await dbContext.Database
            .SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM email_template_versions
                WHERE email_template_id = {templateId} AND version_id = {versionId}
                FOR UPDATE
                """)
            .SingleOrDefaultAsync(cancellationToken);
        if (found == 0) return null;

        // An archived template is read-only: every change to one of its versions goes through this
        // lock, so refusing here stops a schedule, cancel or delete reaching it.
        if (await dbContext.EmailTemplates.AnyAsync(
                t => t.Id == templateId && t.ArchivedAtUtc != null, cancellationToken))
        {
            return null;
        }

        var version = await dbContext.EmailTemplateVersions
            .SingleOrDefaultAsync(v => v.EmailTemplateId == templateId && v.VersionId == versionId, cancellationToken);

        // The FOR UPDATE above may have waited behind another transaction's commit. If this
        // context already tracked the row from an earlier read in the same request (GetDetailAsync
        // or CurrentDraftAsync, both queried before the lock was taken), EF's identity map would
        // otherwise hand back that pre-lock instance untouched rather than what just became true.
        if (version is not null)
        {
            await dbContext.ChangeTracker.Entries<EmailTemplateVersion>()
                .Single(e => e.Entity.Id == version.Id).ReloadAsync(cancellationToken);
        }

        return version;
    }

    // Locks the email_templates row FOR NO KEY UPDATE: the first lock any change to a template
    // or its versions takes, before a version row (see LockVersionAsync). It does not block a
    // version insert's foreign key check, which takes only a key-share lock.
    private Task LockTemplateAsync(Guid templateId, CancellationToken cancellationToken) =>
        dbContext.Database
            .SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM email_templates WHERE id = {templateId} FOR NO KEY UPDATE
                """)
            .ToListAsync(cancellationToken);

    private async Task<string> UniqueKeyAsync(string baseSlug, CancellationToken cancellationToken)
    {
        var candidate = baseSlug;
        var suffix = 1;
        while (await dbContext.EmailTemplates.AnyAsync(t => t.Key == candidate, cancellationToken))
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

    private static EmailTemplateVersionDto Map(EmailTemplateVersion v, bool isLive) => new()
    {
        Id = v.Id,
        VersionId = v.VersionId,
        IsLive = isLive,
        PublishFromUtc = v.PublishFromUtc,
        PublishToUtc = v.PublishToUtc,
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
