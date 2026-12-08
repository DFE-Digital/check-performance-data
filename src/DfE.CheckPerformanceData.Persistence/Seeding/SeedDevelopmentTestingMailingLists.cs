using System.Diagnostics.CodeAnalysis;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Seeding;

// Puts the lists the Email sign-up test page joins back as shipped: created when missing, and
// renamed, reopened, closed or undeleted to match. A tester can try those admin flows on a list
// and have it back on the next start, as the test pages themselves come back. Members are left
// alone, so a sign-up made while testing survives a restart.
[ExcludeFromCodeCoverage(Justification = "Development seed data, not product code.")]
public static class SeedDevelopmentTestingMailingLists
{
    public static async Task ExecuteSeedAsync(IPortalDbContext db, CancellationToken ct = default)
    {
        var keys = DevelopmentTestingMailingLists.All.Select(l => l.Key).ToList();
        var existing = await db.MailingLists.IgnoreQueryFilters()
            .Where(l => keys.Contains(l.Key))
            .ToDictionaryAsync(l => l.Key, ct);

        foreach (var shipped in DevelopmentTestingMailingLists.All)
        {
            if (!existing.TryGetValue(shipped.Key, out var list))
            {
                list = new MailingList
                {
                    Id = Guid.NewGuid(),
                    Key = shipped.Key,
                    CreatedAtUtc = DateTime.UtcNow
                };
                db.MailingLists.Add(list);
            }

            list.Name = shipped.Name;
            list.Description = shipped.Description;
            list.IsActive = shipped.IsActive;
            list.NameCollection = shipped.NameCollection;
            list.DeletedAtUtc = null;
            list.DeletedBy = null;
        }

        await db.SaveChangesAsync(ct);
    }
}
