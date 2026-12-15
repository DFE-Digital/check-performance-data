using System.Diagnostics.CodeAnalysis;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace DfE.CheckPerformanceData.Persistence.Seeding;

// Makes made-up signed-in subscribers follow the Email sign-up test page, so the page editor's
// Subscribers tab, Notifications > Pages and Notifications > Subscribers have something to count,
// filter, page through and unsubscribe. Every address is on example.test, a reserved domain, so
// no email reaches anyone. Safe to run again: a follower who is already there is left as is, and
// one a tester unsubscribed comes back on the next start. Does nothing when the page is missing.
[ExcludeFromCodeCoverage(Justification = "Development seed data, not product code.")]
public static class SeedDevelopmentTestingPageFollowers
{
    // The Email sign-up test page, as shipped in Data/Import/development-testing.json.
    public static readonly Guid EmailSignUpTestPageId = Guid.Parse("00000000-cd94-4a01-8f01-0000000e010a");

    public const int FollowerCount = 25;

    private static readonly string[] FirstNames =
    [
        "Avery", "Blake", "Casey", "Drew", "Emery", "Finley", "Gray", "Harper", "Indigo", "Jules",
        "Kit", "Lane", "Morgan", "Noel", "Oakley", "Parker", "Quinn", "Riley", "Sage", "Tatum",
        "Umber", "Vale", "Wren", "Xen", "Yael"
    ];

    public static async Task ExecuteSeedAsync(IPortalDbContext db, CancellationToken ct = default)
    {
        if (!await db.PageNodes.AnyAsync(p => p.Id == EmailSignUpTestPageId, ct)) return;

        var userSubs = Enumerable.Range(1, FollowerCount).Select(UserSub).ToList();
        var existing = await db.Subscribers
            .Where(s => s.UserSub != null && userSubs.Contains(s.UserSub))
            .Include(s => s.PageSubscriptions)
            .ToDictionaryAsync(s => s.UserSub!, ct);

        var now = DateTime.UtcNow;
        for (var n = 1; n <= FollowerCount; n++)
        {
            var sub = UserSub(n);
            if (!existing.TryGetValue(sub, out var subscriber))
            {
                subscriber = new Subscriber
                {
                    Id = Guid.NewGuid(),
                    UserSub = sub,
                    EmailNormalised = $"{sub}@example.test",
                    DisplayName = $"{FirstNames[n - 1]} Follower",
                    Origin = "SignedIn",
                    ConfirmedAtUtc = now,
                    DigestCadence = DigestCadence.Immediate,
                    OrganisationName = "Example Test School",
                    CreatedAtUtc = now.AddMinutes(-n)
                };
                db.Subscribers.Add(subscriber);
            }

            if (subscriber.PageSubscriptions.All(p => p.PageNodeId != EmailSignUpTestPageId))
            {
                db.PageSubscriptions.Add(new PageSubscription
                {
                    Id = Guid.NewGuid(),
                    SubscriberId = subscriber.Id,
                    PageNodeId = EmailSignUpTestPageId,
                    CreatedAtUtc = now.AddMinutes(-n)
                });
            }
        }

        await db.SaveChangesAsync(ct);
    }

    private static string UserSub(int n) => $"dev-follower-{n:00}";
}
