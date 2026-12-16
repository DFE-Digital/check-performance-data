using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Web.Admin.Nav;

namespace DfE.CheckPerformanceData.UnitTests.Admin;

// Locks in the two nav-key constants and the corresponding AllSections entries so the
// admin gate + section-access grid stay in sync. Downstream plans hang RequireAdminSection
// attributes off AdminNavKeys.SearchAnalytics / MessagesInbox; without the AllSections
// entry the seeder never grants admins access to either surface, so the [RequireAdminSection]
// gate returns 404 on a fresh DB and the phase would ship broken.
public sealed class DefaultAdminAccessSeederTests
{
    [Fact]
    public void AdminNavKeys_SearchAnalytics_HasKebabCaseValue()
    {
        Assert.Equal("search-analytics", AdminNavKeys.SearchAnalytics);
    }

    [Fact]
    public void AdminNavKeys_MessagesInbox_HasKebabCaseValue()
    {
        Assert.Equal("messages-inbox", AdminNavKeys.MessagesInbox);
    }

    [Fact]
    public void AllSections_ContainsSearchAnalytics()
    {
        Assert.Contains("search-analytics", DefaultAdminAccessSeeder.AllSections);
    }

    // The contact messages controller is gated on AdminNavKeys.ContactMessages. Without the grant
    // an admin gets 404 on /admin/contact-messages.
    [Fact]
    public void AllSections_ContainsContactMessages()
    {
        Assert.Contains(AdminNavKeys.ContactMessages, DefaultAdminAccessSeeder.AllSections);
    }

    [Fact]
    public void AllSections_ContainsMessagesInbox()
    {
        Assert.Contains("messages-inbox", DefaultAdminAccessSeeder.AllSections);
    }

    // The egress controller is gated on AdminNavKeys.Egress; without a matching grant a fresh-DB
    // admin would 404 on /admin/egress (AB#294553).
    [Fact]
    public void AllSections_ContainsEgress()
    {
        Assert.Contains(AdminNavKeys.Egress, DefaultAdminAccessSeeder.AllSections);
        Assert.Equal("egress", AdminNavKeys.Egress);
    }

    // The runs history controller is gated on its own key, and the sidebar filters tiles by their
    // own key, so the tile needs its own grant (AB#294590). The seeder tops the admin role up on
    // every start, so existing databases get it on deploy.
    [Fact]
    public void AllSections_ContainsEgressRuns()
    {
        Assert.Contains(AdminNavKeys.EgressRuns, DefaultAdminAccessSeeder.AllSections);
        Assert.Equal("egress-runs", AdminNavKeys.EgressRuns);
    }

    // AB#294592: the audit log is a root tile gated by its own key; without the grant the tile is
    // hidden and /admin/audit-log 404s even for an admin.
    [Fact]
    public void AllSections_ContainsAuditLog()
    {
        Assert.Contains(AdminNavKeys.AuditLog, DefaultAdminAccessSeeder.AllSections);
    }

    // The group is a container only: access is implied by the tile, so it must NOT be a section
    // (the same rule as cms-admin / system-admin).
    [Fact]
    public void AllSections_DoesNotContainTheEgressGroup()
    {
        Assert.Equal("egress-group", AdminNavKeys.EgressGroup);
        Assert.DoesNotContain(AdminNavKeys.EgressGroup, DefaultAdminAccessSeeder.AllSections);
    }

    // The two lists MUST stay in sync — the seeder's comment above the list literally
    // says so, and the [RequireAdminSection(AdminNavKeys.X)] gate only lets a user
    // through if AdminSectionAccess has a matching row for their role. Guards against
    // silently drifting one const without the other.
    [Fact]
    public void AllSections_MatchesAdminNavKeysConstants()
    {
        Assert.Contains(AdminNavKeys.SearchAnalytics, DefaultAdminAccessSeeder.AllSections);
        Assert.Contains(AdminNavKeys.MessagesInbox, DefaultAdminAccessSeeder.AllSections);
    }

    // The Test-data sub-group's landing / seed controllers are gated by the group key
    // itself so the SUM of "may I hit this surface at all?" collapses to a single admin
    // section grant. Absence would 404 the seeder page for a fresh-DB admin.
    [Fact]
    public void AdminNavKeys_TestDataGroup_HasKebabCaseValue()
    {
        Assert.Equal("test-data-group", AdminNavKeys.TestDataGroup);
    }

    [Fact]
    public void AdminNavKeys_SeedSampleSearchData_HasKebabCaseValue()
    {
        Assert.Equal("seed-sample-search-data", AdminNavKeys.SeedSampleSearchData);
    }

    [Fact]
    public void AllSections_ContainsTestDataGroup()
    {
        Assert.Contains("test-data-group", DefaultAdminAccessSeeder.AllSections);
    }

    // The tile itself needs its own grant so FilterByAccess renders it in the sidebar
    // for admins (canAccessSection is checked per-tile-Key on entries that have a URL).
    // Without this the admin would see the group container heading but nothing under it.
    [Fact]
    public void AllSections_ContainsSeedSampleSearchData()
    {
        Assert.Contains("seed-sample-search-data", DefaultAdminAccessSeeder.AllSections);
    }

    // Window administration. The three nav entries were registered from the start but had no
    // grant, so FilterByAccess (which checks each tile's own Key) hid the group entirely and the
    // sidebar offered no way to create or manage a window. Each needs its own row.
    [Theory]
    [InlineData("window-admin")]
    [InlineData("new-window")]
    [InlineData("manage-window")]
    public void AllSections_ContainsTheWindowAdministrationSections(string section)
    {
        Assert.Contains(section, DefaultAdminAccessSeeder.AllSections);
    }

    [Fact]
    public void AdminNavKeys_WindowAdministration_HaveKebabCaseValues()
    {
        Assert.Equal("window-admin", AdminNavKeys.WindowAdmin);
        Assert.Equal("new-window", AdminNavKeys.NewWindow);
        Assert.Equal("manage-window", AdminNavKeys.ManageWindow);
    }

    [Fact]
    public void AllSections_ContainsSiteAssets()
    {
        Assert.Equal("site-assets", AdminNavKeys.SiteAssets);
        Assert.Contains(AdminNavKeys.SiteAssets, DefaultAdminAccessSeeder.AllSections);
    }

    // Script and stylesheet control over every public page is an administrator's call; editors
    // are not granted it by default.
    [Fact]
    public async Task SeedIfEmpty_GivesSiteAssetsToAdminsOnly()
    {
        var repository = NSubstitute.Substitute.For<IAdminSectionAccessRepository>();
        IReadOnlyList<RoleSectionAccessGrant>? seeded = null;
        await repository.SeedAsync(NSubstitute.Arg.Do<IReadOnlyList<RoleSectionAccessGrant>>(g => seeded = g), NSubstitute.Arg.Any<string?>());

        await new DefaultAdminAccessSeeder(repository).SeedIfEmptyAsync();

        Assert.Contains(seeded!, g => g.RoleName == DefaultAdminAccessSeeder.AdminRole && g.SectionKey == "site-assets");
        Assert.DoesNotContain(seeded!, g => g.RoleName == DefaultAdminAccessSeeder.EditorRole && g.SectionKey == "site-assets");
    }

    // Banners are content, so editors get them on a fresh database as well as admins (#566).
    [Fact]
    public async Task SeedIfEmpty_GivesHomeBannersToEditors()
    {
        var repository = NSubstitute.Substitute.For<IAdminSectionAccessRepository>();
        IReadOnlyList<RoleSectionAccessGrant>? seeded = null;
        await repository.SeedAsync(NSubstitute.Arg.Do<IReadOnlyList<RoleSectionAccessGrant>>(g => seeded = g), NSubstitute.Arg.Any<string?>());

        await new DefaultAdminAccessSeeder(repository).SeedIfEmptyAsync();

        Assert.Contains(seeded!, g => g.RoleName == DefaultAdminAccessSeeder.EditorRole && g.SectionKey == "home-banners");
    }

    [Fact]
    public void AllSections_ContainsHomeBanners()
    {
        Assert.Contains(AdminNavKeys.HomeBanners, DefaultAdminAccessSeeder.AllSections);
        Assert.Equal("home-banners", AdminNavKeys.HomeBanners);
    }
    // The media library is part of building pages, so it goes to every role that gets the CMS
    // pages section by default, as well as to admin.
    [Fact]
    public void AllSections_ContainsMedia()
    {
        Assert.Contains(AdminNavKeys.Media, DefaultAdminAccessSeeder.AllSections);
        Assert.Equal("media", AdminNavKeys.Media);
    }

    [Fact]
    public async Task SeedIfEmpty_GivesMediaToEveryRoleThatGetsContentPages()
    {
        var repository = NSubstitute.Substitute.For<IAdminSectionAccessRepository>();
        IReadOnlyList<RoleSectionAccessGrant>? seeded = null;
        await repository.SeedAsync(NSubstitute.Arg.Do<IReadOnlyList<RoleSectionAccessGrant>>(g => seeded = g), NSubstitute.Arg.Any<string?>());

        await new DefaultAdminAccessSeeder(repository).SeedIfEmptyAsync();

        var contentPageRoles = seeded!.Where(g => g.SectionKey == "content-pages").Select(g => g.RoleName).ToList();
        Assert.Contains(DefaultAdminAccessSeeder.AdminRole, contentPageRoles);
        Assert.Contains(DefaultAdminAccessSeeder.EditorRole, contentPageRoles);
        foreach (var role in contentPageRoles)
        {
            Assert.Contains(seeded!, g => g.RoleName == role && g.SectionKey == "media");
        }
    }
}
