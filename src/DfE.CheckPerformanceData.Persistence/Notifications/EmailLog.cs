using System.Text.Json;
using System.Text.RegularExpressions;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Common;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static DfE.CheckPerformanceData.Persistence.Configurations.EmailLogEntryConfiguration;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>
/// The email log. A singleton that opens a scope, and so a database context of its own, for every
/// call: the journey sender is a singleton too, and the module senders run inside units of work
/// (the outbox drains inside a transaction) that a log row must never save or roll back.
/// </summary>
public sealed partial class EmailLog : IEmailLog
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<EmailLog> _logger;
    private readonly TimeProvider _clock;
    private readonly int _purgeBatchSize;

    public EmailLog(
        IServiceScopeFactory scopes, ILogger<EmailLog> logger, TimeProvider? clock = null, int purgeBatchSize = 1000)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(purgeBatchSize, 1);
        _scopes = scopes;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
        _purgeBatchSize = purgeBatchSize;
    }

    /// <summary>How many matches a search counts. Past this the page says "more than", and the
    /// admin narrows the search.</summary>
    public const int DefaultSearchMatchCap = 1000;

    /// <summary>Tests set a small cap.</summary>
    internal int SearchMatchCap { get; init; } = DefaultSearchMatchCap;

    public async Task RecordAsync(EmailLogRecord record, CancellationToken ct = default)
    {
        try
        {
            var entry = new EmailLogEntry
            {
                Id = Guid.NewGuid(),
                CreatedAtUtc = _clock.GetUtcNow().UtcDateTime,
                Source = Fit(record.Source.ToString(), SourceLength)!,
                TemplateKey = Fit(record.TemplateKey, TemplateKeyLength) ?? string.Empty,
                Recipient = Fit(Normalise(record.Recipient), RecipientLength)!,
                Subject = Fit(EmailLinkRedaction.Redact(record.Subject), SubjectLength) ?? string.Empty,
                TemplateId = Fit(record.TemplateId, TemplateIdLength),
                PersonalisationJson = JsonSerializer.Serialize(Redact(record.Personalisation)),
                ClientReference = Fit(record.ClientReference, ClientReferenceLength),
                UnsubscribeUrl = Fit(EmailLinkRedaction.Redact(record.UnsubscribeUrl), UnsubscribeUrlLength),
                Outcome = Fit(record.Outcome.ToString(), OutcomeLength)!,
                OutcomeDetail = Fit(EmailLinkRedaction.Redact(record.OutcomeDetail), OutcomeDetailLength),
                NotifyMessageId = Fit(record.NotifyMessageId, NotifyMessageIdLength),
                SentBy = Fit(record.SentBy ?? EmailLogSentByScope.Current, SentByLength),
                ResendOfId = EmailLogResendScope.Current
            };

            await using var scope = _scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IPortalDbContext>();

            // The row masks the confirm link, so the sign-up it was for is kept as the id of the
            // token row. A resend renews that sign-up and no other.
            entry.ConfirmTokenId = await ConfirmTokenIdAsync(db, record, ct);
            db.EmailLogEntries.Add(entry);
            await db.SaveChangesAsync(ct);

            // A sign-up email is sent after a check that the person exists. An erasure that landed
            // between that check and this write has already deleted the log, so a row written now
            // would bring the address back. With no subscriber to hold the address (a Blocked row,
            // which the erasure leaves, is not one), the row is removed again. A test email is
            // logged for the admins and needs no subscriber, so only sign-up emails are checked.
            if (record.Source == EmailLogSource.Module && IsSignupEmail(record.TemplateKey)
                && !await db.Subscribers.AsNoTracking()
                    .AnyAsync(s => s.EmailNormalised == entry.Recipient && s.Origin != "Blocked", ct))
            {
                await db.EmailLogEntries.Where(e => e.Id == entry.Id).ExecuteDeleteAsync(ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The host is shutting down. That is not a failure of the log, so nothing is reported.
        }
        catch (Exception ex)
        {
            // Never the address: this warning goes to the shared log sinks, the row would not have.
            _logger.LogWarning(
                "Could not write the email log row for a {Source} {TemplateKey} email ({Outcome}). {ExceptionType}: {Error}",
                record.Source, record.TemplateKey, record.Outcome, ex.GetType().Name, SendErrorText.Redact(ex.Message));
        }
    }

    private static bool IsSignupEmail(string templateKey) =>
        templateKey is EmailLogTemplateKeys.ListSignupConfirmation
            or EmailLogTemplateKeys.PageFollowConfirmation
            or EmailLogTemplateKeys.PageFollowWelcome;

    private static async Task<Guid?> ConfirmTokenIdAsync(
        IPortalDbContext db, EmailLogRecord record, CancellationToken ct)
    {
        var texts = (record.Personalisation ?? new Dictionary<string, object?>()).Values
            .OfType<string>().Append(record.Subject).Append(record.UnsubscribeUrl);
        var hashes = texts
            .Where(t => !string.IsNullOrEmpty(t))
            .SelectMany(t => ConfirmLink().Matches(t!).Select(m => m.Groups["token"].Value))
            .Select(SubscriberTokenService.HashForLookup)
            .OfType<string>()
            .Distinct()
            .ToList();
        if (hashes.Count == 0) return null;

        var scope = nameof(SubscriberTokenScope.ConfirmAddress);
        return await db.SubscriberTokens.AsNoTracking()
            .Where(t => hashes.Contains(t.TokenHash) && t.Scope == scope)
            .OrderByDescending(t => t.CreatedAtUtc)
            .Select(t => (Guid?)t.Id)
            .FirstOrDefaultAsync(ct);
    }

    [GeneratedRegex("/notifications/confirm/(?<token>[A-Za-z0-9_-]{32,})", RegexOptions.CultureInvariant)]
    private static partial Regex ConfirmLink();

    // Every admin with the email log grant reads these rows, so no row keeps a live link. A token
    // link keeps its path and loses its token. A resend gets fresh links (IEmailLinkRenewer).
    private static Dictionary<string, object?> Redact(IReadOnlyDictionary<string, object?>? personalisation) =>
        (personalisation ?? new Dictionary<string, object?>()).ToDictionary(
            kv => kv.Key, kv => kv.Value is string text ? EmailLinkRedaction.Redact(text) : kv.Value);

    public async Task<EmailLogPage> ListAsync(
        int page, int pageSize, EmailLogOutcome? outcome, string? search, CancellationToken ct = default)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPortalDbContext>();

        IQueryable<EmailLogEntry> query = db.EmailLogEntries;
        if (!string.IsNullOrWhiteSpace(search))
        {
            // personalisation is jsonb, which LINQ cannot ILIKE, so the match is raw SQL and the
            // filter, ordering and paging compose on top of it. Its values are matched as the text
            // they decode to (not their JSON, where a backslash or quote would be escaped).
            var pattern = "%" + EscapeLike(search.Trim()) + "%";
            query = db.EmailLogEntries.FromSqlInterpolated($@"
                SELECT * FROM email_log_entries
                WHERE recipient ILIKE {pattern}
                   OR client_reference ILIKE {pattern}
                   OR subject ILIKE {pattern}
                   OR CASE WHEN jsonb_typeof(personalisation) = 'object'
                           THEN EXISTS (SELECT 1 FROM jsonb_each_text(personalisation) AS v
                                        WHERE v.value ILIKE {pattern})
                           ELSE false END");
        }
        query = query.AsNoTracking();
        if (outcome is { } wanted)
        {
            var value = wanted.ToString();
            query = query.Where(e => e.Outcome == value);
        }

        var skip = PageOffset.Skip(page, pageSize);
        if (!string.IsNullOrWhiteSpace(search))
        {
            return await SearchPageAsync(db, query, skip, pageSize, ct);
        }

        var total = await query.CountAsync(ct);
        var rows = await query
            .OrderByDescending(e => e.CreatedAtUtc).ThenByDescending(e => e.Id)
            .Skip(skip).Take(pageSize)
            .ToListAsync(ct);

        return new EmailLogPage(await WithSendKindsAsync(db, rows.Select(ToView).ToList(), ct), total);
    }

    // A search cannot use an index (it matches inside the text), so it reads the table once: the
    // ids of the newest matches, up to one past the cap, in page order. The count and the page both
    // come from that list, and the page's rows are then read by primary key. A count and a page
    // query would each read the whole table.
    private async Task<EmailLogPage> SearchPageAsync(
        IPortalDbContext db, IQueryable<EmailLogEntry> matches, int skip, int pageSize, CancellationToken ct)
    {
        var ids = await matches
            .OrderByDescending(e => e.CreatedAtUtc).ThenByDescending(e => e.Id)
            .Select(e => e.Id)
            .Take(SearchMatchCap + 1)
            .ToListAsync(ct);

        var capped = ids.Count > SearchMatchCap;
        var pageIds = ids.Take(SearchMatchCap).Skip(skip).Take(pageSize).ToList();
        var byId = pageIds.Count == 0
            ? new Dictionary<Guid, EmailLogEntry>()
            : await db.EmailLogEntries.AsNoTracking()
                .Where(e => pageIds.Contains(e.Id))
                .ToDictionaryAsync(e => e.Id, ct);

        // A row deleted between the two reads is left out.
        var rows = await WithSendKindsAsync(db, pageIds.Where(byId.ContainsKey).Select(id => ToView(byId[id])).ToList(), ct);
        return new EmailLogPage(rows, Math.Min(ids.Count, SearchMatchCap), capped);
    }

    public async Task<EmailLogEntryView?> GetAsync(Guid id, CancellationToken ct = default)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPortalDbContext>();
        var row = await db.EmailLogEntries.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct);
        return row is null ? null : (await WithSendKindsAsync(db, [ToView(row)], ct))[0];
    }

    // An admin's delete is audited. The bulk delete skips the automatic audit, so the entry is
    // written here, in the same transaction. It holds the masked address only, never the content.
    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPortalDbContext>();
        var userId = scope.ServiceProvider.GetService<ICurrentUserService>()?.UserId;

        return await db.ExecuteInTransactionAsync(async () =>
        {
            db.ChangeTracker.Clear();
            var row = await db.EmailLogEntries.AsNoTracking()
                .Where(e => e.Id == id)
                .Select(e => new { e.TemplateKey, e.Recipient, e.CreatedAtUtc, e.Outcome })
                .SingleOrDefaultAsync(ct);
            if (row is null) return false;

            if (await db.EmailLogEntries.Where(e => e.Id == id).ExecuteDeleteAsync(ct) == 0) return false;

            db.AuditEntries.Add(new AuditEntry
            {
                EntityType = nameof(EmailLogEntry),
                EntityId = id.ToString(),
                Action = "Delete",
                OldValues = JsonSerializer.Serialize(new
                {
                    templateKey = row.TemplateKey,
                    recipient = RecipientMask.Mask(row.Recipient),
                    createdAtUtc = row.CreatedAtUtc,
                    outcome = row.Outcome
                }),
                Timestamp = _clock.GetUtcNow().UtcDateTime,
                UserId = userId
            });
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
    }

    public async Task<DateTime?> TryClaimResendAsync(Guid id, string by, CancellationToken ct = default)
    {
        // Cut to whole microseconds, the precision PostgreSQL keeps, so the release can match the
        // stored value exactly.
        var clock = _clock.GetUtcNow().UtcDateTime;
        var now = new DateTime(clock.Ticks - clock.Ticks % 10, DateTimeKind.Utc);
        var claimableBefore = now - IEmailLog.ResendCooldown;
        var resentBy = Fit(by, ResentByLength);

        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPortalDbContext>();
        // One UPDATE with the condition in its WHERE clause. PostgreSQL re-checks the condition
        // after a concurrent update commits, so only one of two simultaneous claims changes the row.
        var claimed = await db.EmailLogEntries
            .Where(e => e.Id == id && (e.ResentAtUtc == null || e.ResentAtUtc < claimableBefore))
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.ResentAtUtc, now)
                .SetProperty(e => e.ResentBy, resentBy), ct) > 0;
        return claimed ? now : null;
    }

    public async Task<bool> ReleaseResendClaimAsync(
        Guid id, string by, DateTime claimedAtUtc, DateTime? previousResentAtUtc, string? previousResentBy,
        CancellationToken ct = default)
    {
        var holder = Fit(by, ResentByLength);
        var previousBy = previousResentBy is null ? null : Fit(previousResentBy, ResentByLength);

        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPortalDbContext>();
        return await db.EmailLogEntries
            .Where(e => e.Id == id && e.ResentBy == holder && e.ResentAtUtc == claimedAtUtc)
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.ResentAtUtc, previousResentAtUtc)
                .SetProperty(e => e.ResentBy, previousBy), ct) > 0;
    }

    public async Task<bool> MarkFoundSentAsync(
        string clientReference, string recipient, string notifyMessageId, CancellationToken ct = default)
    {
        // Rows are stored normalised, so normalising the question is enough to ignore case.
        var to = Fit(Normalise(recipient), RecipientLength);
        var failed = EmailLogOutcome.Failed.ToString();

        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPortalDbContext>();
        var newest = await db.EmailLogEntries
            .Where(e => e.ClientReference == clientReference && e.Recipient == to && e.Outcome == failed)
            .OrderByDescending(e => e.CreatedAtUtc).ThenByDescending(e => e.Id)
            .Select(e => (Guid?)e.Id)
            .FirstOrDefaultAsync(ct);
        if (newest is null) return false;

        // Conditional on the row still being failed, so two workers record it once.
        return await db.EmailLogEntries
            .Where(e => e.Id == newest && e.Outcome == failed)
            .ExecuteUpdateAsync(set => set
                .SetProperty(e => e.Outcome, EmailLogOutcome.Sent.ToString())
                .SetProperty(e => e.NotifyMessageId, Fit(notifyMessageId, NotifyMessageIdLength))
                .SetProperty(e => e.OutcomeDetail, FoundSentDetail), ct) > 0;
    }

    /// <summary>What the log says about an email that an attempt reported as failed, but that
    /// GOV.UK Notify had accepted.</summary>
    public const string FoundSentDetail =
        "The attempt got no clear answer, but GOV.UK Notify had accepted the email. It was not sent again.";

    // In batches, each its own statement, so a backlog after a long gap or a shorter retention
    // period never becomes one long delete. A stop between batches leaves no row half deleted.
    public async Task<int> PurgeOlderThanAsync(DateTime cutoffUtc, CancellationToken ct = default)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPortalDbContext>();

        var total = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var batch = db.EmailLogEntries
                .Where(e => e.CreatedAtUtc < cutoffUtc)
                .Select(e => e.Id)
                .Take(_purgeBatchSize);
            var deleted = await db.EmailLogEntries.Where(e => batch.Contains(e.Id)).ExecuteDeleteAsync(ct);

            total += deleted;
            if (deleted < _purgeBatchSize) return total;
        }
    }

    // Trimmed and lower-cased, valid or not, so a malformed address a sender still tried is findable.
    private static string Normalise(string? email) => EmailAddressNormaliser.Normalise(email);


    // An outbox email carries its send id as the client reference, and the send says what kind of
    // email it was (a page change, a welcome, a summary), which the template key does not.
    private static async Task<List<EmailLogEntryView>> WithSendKindsAsync(
        IPortalDbContext db, List<EmailLogEntryView> views, CancellationToken ct)
    {
        var sendIds = views
            .Select(v => Guid.TryParse(v.ClientReference, out var id) ? id : (Guid?)null)
            .OfType<Guid>().Distinct().ToList();
        if (sendIds.Count == 0) return views;

        var kinds = await db.NotificationSends.AsNoTracking()
            .Where(s => sendIds.Contains(s.Id))
            .Select(s => new { s.Id, s.Kind })
            .ToDictionaryAsync(s => s.Id, s => s.Kind, ct);

        return views
            .Select(v => Guid.TryParse(v.ClientReference, out var id) && kinds.TryGetValue(id, out var kind)
                ? v with { SendKind = kind }
                : v)
            .ToList();
    }
    // Makes the user's text match literally in a LIKE pattern (backslash is LIKE's default escape).
    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static string? Fit(string? value, int length) =>
        value is not null && value.Length > length ? value[..length] : value;

    private static EmailLogEntryView ToView(EmailLogEntry e) => new()
    {
        Id = e.Id,
        CreatedAtUtc = DateTime.SpecifyKind(e.CreatedAtUtc, DateTimeKind.Utc),
        Source = Enum.TryParse<EmailLogSource>(e.Source, out var source) ? source : EmailLogSource.Module,
        TemplateKey = e.TemplateKey,
        Recipient = e.Recipient,
        Subject = e.Subject,
        TemplateId = e.TemplateId,
        Personalisation = ReadPersonalisation(e.PersonalisationJson),
        ClientReference = e.ClientReference,
        UnsubscribeUrl = e.UnsubscribeUrl,
        Outcome = Enum.TryParse<EmailLogOutcome>(e.Outcome, out var outcome) ? outcome : EmailLogOutcome.Failed,
        OutcomeDetail = e.OutcomeDetail,
        NotifyMessageId = e.NotifyMessageId,
        ResentAtUtc = e.ResentAtUtc is { } resent ? DateTime.SpecifyKind(resent, DateTimeKind.Utc) : null,
        ResentBy = e.ResentBy,
        SentBy = e.SentBy,
        DeliveryStatus = e.DeliveryStatus,
        ResendOfId = e.ResendOfId,
        ConfirmTokenId = e.ConfirmTokenId
    };

    // Values come back as the text Notify was given: strings as themselves, anything else (a number,
    // a list) as its JSON.
    private static IReadOnlyDictionary<string, string?> ReadPersonalisation(string json)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return values;

        foreach (var property in doc.RootElement.EnumerateObject())
        {
            values[property.Name] = property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString(),
                JsonValueKind.Null => null,
                _ => property.Value.GetRawText()
            };
        }
        return values;
    }
}
