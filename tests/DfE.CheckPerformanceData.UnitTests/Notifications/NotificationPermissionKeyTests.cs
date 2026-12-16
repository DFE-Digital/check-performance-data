using System.Reflection;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// A section key that exists in AdminNavKeys but not in DefaultAdminAccessSeeder.AllSections has no
// row in the roles grid, can never be ticked, and 404s for everyone — administrators included —
// permanently, with nothing on screen to say why. The repo's own comments record this biting twice
// already (window-admin, test-data-group).
//
// So this is table-driven over the whole key set rather than a spot-check per key: a tenth key
// added later without a matching seeder entry fails here rather than in production.
public class NotificationPermissionKeyTests
{
    // The grantable keys. The container is deliberately excluded — see below.
    private static readonly string[] Keys =
    [
        AdminNavKeys.NotificationTemplates,
        AdminNavKeys.NotificationTemplatePublish,
        AdminNavKeys.NotificationTemplateTestSend,
        AdminNavKeys.MailingLists,
        AdminNavKeys.MailingListExport,
        AdminNavKeys.NotificationRules,
        AdminNavKeys.NotificationSend,
        AdminNavKeys.NotificationSends,
        AdminNavKeys.NotificationStats,
        AdminNavKeys.NotificationSettings,
        AdminNavKeys.NotificationTestEmail,
        AdminNavKeys.Subscribers,
        AdminNavKeys.SubscriberErase,
        AdminNavKeys.PageFollowers,
        AdminNavKeys.EmailLog,
        AdminNavKeys.EmailLogManage
    ];

    public static TheoryData<string> GrantableKeys()
    {
        var data = new TheoryData<string>();
        foreach (var key in Keys) data.Add(key);
        return data;
    }

    [Theory]
    [MemberData(nameof(GrantableKeys))]
    public void EveryGrantableKey_HasASeederEntry(string key)
    {
        Assert.Contains(key, DefaultAdminAccessSeeder.AllSections);
    }

    [Fact]
    public void TheContainerKey_IsNotGrantable()
    {
        // Access to a group is implied by access to any of its children, exactly as with the CMS
        // and System containers. Granting it separately would put a row in the grid that does
        // nothing.
        Assert.DoesNotContain(AdminNavKeys.NotificationsGroup, DefaultAdminAccessSeeder.AllSections);
    }

    [Fact]
    public void EveryNotificationConstOnAdminNavKeys_IsEitherGrantableOrTheContainer()
    {
        // Catches the reverse mistake: a const added to AdminNavKeys and wired to a
        // [RequireAdminSection] gate, but never added to this test's list or to the seeder.
        var declared = typeof(AdminNavKeys)
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(f => f is { IsLiteral: true, IsInitOnly: false } && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .Where(v => v.StartsWith("notification", StringComparison.Ordinal)
                     || v.StartsWith("subscriber", StringComparison.Ordinal)
                     || v.StartsWith("page-followers", StringComparison.Ordinal)
                     || v.StartsWith("email-log", StringComparison.Ordinal)
                     || v.StartsWith("mailing-list", StringComparison.Ordinal))
            .ToList();

        var known = Keys.Append(AdminNavKeys.NotificationsGroup).ToHashSet(StringComparer.Ordinal);

        Assert.All(declared, key => Assert.Contains(key, known));
    }

    [Fact]
    public void NoNotificationKeyIsDuplicated()
    {
        Assert.Equal(Keys.Length, Keys.Distinct(StringComparer.Ordinal).Count());
    }

    // ── What the seeder actually grants ─────────────────────────────────────

    [Fact]
    public async Task AFreshDatabase_GivesEditorsTheSendAndReadKeysOnly()
    {
        var repository = new RecordingRepository(empty: true);

        await new DefaultAdminAccessSeeder(repository).SeedIfEmptyAsync();

        var editor = repository.Seeded
            .Where(g => g.RoleName == DefaultAdminAccessSeeder.EditorRole)
            .Select(g => g.SectionKey)
            .ToList();

        Assert.Contains(AdminNavKeys.NotificationSend, editor);
        Assert.Contains(AdminNavKeys.NotificationSends, editor);
        Assert.Contains(AdminNavKeys.NotificationStats, editor);

        // The client's decision: templates, lists, export and rules stay with administrators.
        Assert.DoesNotContain(AdminNavKeys.NotificationTemplates, editor);
        Assert.DoesNotContain(AdminNavKeys.NotificationTemplatePublish, editor);
        Assert.DoesNotContain(AdminNavKeys.NotificationTemplateTestSend, editor);
        Assert.DoesNotContain(AdminNavKeys.MailingLists, editor);
        Assert.DoesNotContain(AdminNavKeys.MailingListExport, editor);
        Assert.DoesNotContain(AdminNavKeys.NotificationRules, editor);
        Assert.DoesNotContain(AdminNavKeys.NotificationSettings, editor);
        Assert.DoesNotContain(AdminNavKeys.NotificationTestEmail, editor);
        Assert.DoesNotContain(AdminNavKeys.EmailLog, editor);
        Assert.DoesNotContain(AdminNavKeys.EmailLogManage, editor);

        // Subscriber data and erasure, and the follower screens that list addresses, stay with
        // administrators too.
        Assert.DoesNotContain(AdminNavKeys.Subscribers, editor);
        Assert.DoesNotContain(AdminNavKeys.SubscriberErase, editor);
        Assert.DoesNotContain(AdminNavKeys.PageFollowers, editor);

        // And nothing else slips in: of every notification key, editors hold exactly these three.
        Assert.Equal(
            new[] { AdminNavKeys.NotificationSend, AdminNavKeys.NotificationSends, AdminNavKeys.NotificationStats }
                .Order(StringComparer.Ordinal),
            Keys.Where(editor.Contains).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AdministratorsAreGrantedEveryNotificationKey_OnEveryStart()
    {
        // Not only on a fresh database: the admin role is re-granted all of AllSections on every
        // start, which is what makes a newly added key reach administrators without anyone
        // re-saving the roles page. It is also why an administrator cannot be withheld anything.
        var repository = new RecordingRepository(empty: false);

        await new DefaultAdminAccessSeeder(repository).SeedIfEmptyAsync();

        var admin = repository.Seeded
            .Where(g => g.RoleName == DefaultAdminAccessSeeder.AdminRole)
            .Select(g => g.SectionKey)
            .ToList();

        Assert.All(Keys, key => Assert.Contains(key, admin));
    }

    [Fact]
    public async Task OnAPopulatedDatabase_EditorDefaultsAreNotReapplied()
    {
        // The release consequence worth knowing: deploying these keys to QA, pre-production or
        // production grants editors nothing. Somebody has to tick the boxes.
        var repository = new RecordingRepository(empty: false);

        await new DefaultAdminAccessSeeder(repository).SeedIfEmptyAsync();

        Assert.DoesNotContain(repository.Seeded, g => g.RoleName == DefaultAdminAccessSeeder.EditorRole);
    }

    private sealed class RecordingRepository(bool empty) : IAdminSectionAccessRepository
    {
        public List<RoleSectionAccessGrant> Seeded { get; } = [];

        public Task<bool> HasAnyAsync() => Task.FromResult(!empty);

        public Task SeedAsync(IReadOnlyList<RoleSectionAccessGrant> grants, string? userId)
        {
            Seeded.AddRange(grants);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<RoleSectionAccessGrant>> GetAllAsync() =>
            Task.FromResult<IReadOnlyList<RoleSectionAccessGrant>>([]);

        public Task ReplaceRoleAsync(string roleName, IReadOnlyList<string> allowedSections, string? userId) =>
            Task.CompletedTask;
    }

    [Fact]
    public void AllSectionsHasNoDuplicates()
    {
        // A duplicate would make the seeder insert the same grant twice and the grid show two rows.
        Assert.Equal(
            DefaultAdminAccessSeeder.AllSections.Count,
            DefaultAdminAccessSeeder.AllSections.Distinct(StringComparer.Ordinal).Count());
    }
}
