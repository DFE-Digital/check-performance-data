using System.Text;
using DfE.CheckPerformanceData.Application.Common;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Managing mailing lists and getting their membership out.
//
// The service collects lists rather than sending to them, which was the explicit scope. That makes
// the CSV the product rather than a convenience — and makes its safety the main risk here, since
// an export is a file of addresses and organisation names that a person downloads and opens in a
// spreadsheet.
public sealed class MailingListAdminService : IMailingListAdminService
{
    private readonly IPortalDbContext _dbContext;

    public MailingListAdminService(IPortalDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<IReadOnlyList<MailingListSummary>> GetAllAsync(
        CancellationToken cancellationToken = default)
    {
        var rows = await _dbContext.MailingLists
            .Select(l => new
            {
                l.Id, l.Key, l.Name, l.Description, l.IsActive, l.CreatedAtUtc,
                Active = l.Subscriptions.Count(s =>
                    s.Subscriber.ConfirmedAtUtc != null && s.Subscriber.SuppressedAtUtc == null),
                Unconfirmed = l.Subscriptions.Count(s => s.Subscriber.ConfirmedAtUtc == null)
            })
            .ToListAsync(cancellationToken);

        return rows
            .Select(r => new MailingListSummary
            {
                Id = r.Id, Key = r.Key, Name = r.Name, Description = r.Description,
                IsActive = r.IsActive, CreatedAtUtc = r.CreatedAtUtc,
                ActiveMembers = r.Active, UnconfirmedMembers = r.Unconfirmed
            })
            .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<MailingListSummary?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var all = await GetAllAsync(cancellationToken);
        return all.SingleOrDefault(l => l.Id == id);
    }

    public async Task<Guid?> CreateAsync(
        string key, string name, string? description, string? userId,
        CancellationToken cancellationToken = default)
    {
        var normalised = Normalise(key);
        if (string.IsNullOrEmpty(normalised) || string.IsNullOrWhiteSpace(name)) return null;

        // Taken keys are refused rather than silently reusing the existing list: two lists sharing
        // a key would make which one a visitor joined depend on row order.
        if (await _dbContext.MailingLists.AnyAsync(l => l.Key == normalised, cancellationToken))
            return null;

        var id = Guid.NewGuid();
        _dbContext.MailingLists.Add(new MailingList
        {
            Id = id,
            Key = normalised,
            Name = name.Trim(),
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            IsActive = true,
            CreatedAtUtc = DateTime.UtcNow,
            CreatedBy = userId
        });

        await _dbContext.SaveChangesAsync(cancellationToken);
        return id;
    }

    public async Task UpdateAsync(
        Guid id, string name, string? description, string? userId,
        CancellationToken cancellationToken = default)
    {
        var list = await _dbContext.MailingLists.SingleOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (list is null || string.IsNullOrWhiteSpace(name)) return;

        // The key is deliberately not editable. Widgets on published pages point at it, and
        // renaming it would silently break every one of them.
        list.Name = name.Trim();
        list.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task SetActiveAsync(
        Guid id, bool isActive, string? userId, CancellationToken cancellationToken = default)
    {
        await _dbContext.MailingLists
            .Where(l => l.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(l => l.IsActive, isActive), cancellationToken);
    }

    public async Task<IReadOnlyList<MailingListMember>> GetMembersAsync(
        Guid id, MailingListMemberFilter filter, CancellationToken cancellationToken = default)
    {
        var query = _dbContext.ListSubscriptions.Where(s => s.MailingListId == id);

        if (filter.OnlyMailable)
        {
            query = query.Where(s =>
                s.Subscriber.ConfirmedAtUtc != null && s.Subscriber.SuppressedAtUtc == null);
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var term = filter.Search.Trim().ToLowerInvariant();
            query = query.Where(s =>
                s.Subscriber.EmailNormalised.Contains(term) ||
                (s.Subscriber.OrganisationName != null &&
                 s.Subscriber.OrganisationName.ToLower().Contains(term)));
        }

        var rows = await query
            .Select(s => new
            {
                s.Subscriber.EmailNormalised,
                s.Subscriber.DisplayName,
                s.Subscriber.OrganisationName,
                s.Subscriber.Ukprn,
                s.CreatedAtUtc,
                Confirmed = s.Subscriber.ConfirmedAtUtc != null,
                Suppressed = s.Subscriber.SuppressedAtUtc != null
            })
            .ToListAsync(cancellationToken);

        return rows
            .Select(r => new MailingListMember
            {
                Email = r.EmailNormalised,
                DisplayName = r.DisplayName,
                OrganisationName = r.OrganisationName,
                Ukprn = r.Ukprn,
                JoinedAtUtc = r.CreatedAtUtc,
                Confirmed = r.Confirmed,
                Suppressed = r.Suppressed
            })
            .OrderBy(m => m.Email, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<byte[]> ExportCsvAsync(
        Guid id, MailingListMemberFilter filter, CancellationToken cancellationToken = default)
    {
        var members = await GetMembersAsync(id, filter, cancellationToken);

        var builder = new StringBuilder();
        CsvField.AppendRow(builder,
            "Email", "Name", "Organisation", "UKPRN", "Joined", "Confirmed", "Suppressed");

        foreach (var member in members)
        {
            // Every field goes through CsvField: organisation names and display names come from an
            // identity provider and from open signup, so they are not values this service authored.
            // An unescaped one beginning "=" becomes a live formula the moment somebody opens the
            // download.
            CsvField.AppendRow(builder,
                member.Email,
                member.DisplayName,
                member.OrganisationName,
                member.Ukprn,
                member.JoinedAtUtc.ToString("yyyy-MM-dd"),
                member.Confirmed ? "Yes" : "No",
                member.Suppressed ? "Yes" : "No");
        }

        // A UTF-8 BOM, so Excel reads non-ASCII school names correctly instead of as mojibake.
        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(builder.ToString())).ToArray();
    }

    // Keys are lower-cased and hyphenated so an editor typing "KS4 Updates" into a widget prop
    // reaches the list created as "ks4-updates".
    private static string Normalise(string? key) =>
        string.IsNullOrWhiteSpace(key)
            ? string.Empty
            : new string(key.Trim().ToLowerInvariant()
                .Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray())
                .Trim('-');
}
