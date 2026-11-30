using DfE.CheckPerformanceData.Application.Admin;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Admin;

// #931: the four admin roles and their default grants. The grid stays data (admins edit it on
// Role settings), so these tests check the defaults that the seeder writes, not a fixed policy.
public sealed class AdminRoleMatrixTests
{
    [Fact]
    public void TheFourAdminRoles_UseTheDfeSignInRoleCodes()
    {
        Assert.Equal("cypmd_admin", AdminRoles.SuperAdmin);
        Assert.Equal("cypmd_content_access_user", AdminRoles.ContentAdmin);
        Assert.Equal("cypmd_ops_admin", AdminRoles.OpsAdmin);
        Assert.Equal("cypmd_support_admin", AdminRoles.SupportAdmin);
        Assert.Equal(
            [AdminRoles.SuperAdmin, AdminRoles.ContentAdmin, AdminRoles.OpsAdmin, AdminRoles.SupportAdmin],
            AdminRoles.All);
    }

    [Theory]
    [InlineData("view-window-requests")]
    [InlineData("impersonation")]
    public void AllSections_ContainsTheNewSections(string section)
    {
        Assert.Contains(section, DefaultAdminAccessSeeder.AllSections);
    }

    [Fact]
    public void EveryDefaultGrant_IsAKnownSection()
    {
        foreach (var (_, sections) in DefaultAdminAccessSeeder.DefaultGrants)
            Assert.All(sections, s => Assert.Contains(s, DefaultAdminAccessSeeder.AllSections));
    }

    [Fact]
    public void SuperAdmin_HasNoDefaultGrantList_BecauseItAlwaysHasEverySection()
    {
        Assert.DoesNotContain(AdminRoles.SuperAdmin, DefaultAdminAccessSeeder.DefaultGrants.Keys);
    }

    [Fact]
    public void ContentAdmin_GetsTheDashboardAndTheCms_Only()
    {
        Assert.Equal(
            ["dashboard", "content-pages", "content-blocks", "home-banners", "media", "deleted-pages",
                "content-staging", "search-analytics"],
            DefaultAdminAccessSeeder.DefaultGrants[AdminRoles.ContentAdmin]);
    }

    [Fact]
    public void OpsAdmin_GetsTheCms_Messages_WindowRequests_Egress_AuditLog_AndImpersonation()
    {
        Assert.Equal(
            ["dashboard", "content-pages", "content-blocks", "home-banners", "media", "deleted-pages",
                "content-staging", "search-analytics", "messages-inbox", "dead-letter-queue",
                "view-window-requests", "egress", "egress-runs", "audit-log", "impersonation"],
            DefaultAdminAccessSeeder.DefaultGrants[AdminRoles.OpsAdmin]);
    }

    [Fact]
    public void SupportAdmin_GetsWindowRequestsAndImpersonation_Only()
    {
        Assert.Equal(
            ["view-window-requests", "impersonation"],
            DefaultAdminAccessSeeder.DefaultGrants[AdminRoles.SupportAdmin]);
    }

    [Fact]
    public async Task SeedIfEmpty_OnAnEmptyTable_WritesTheDefaultsForEveryRole()
    {
        var repository = Substitute.For<IAdminSectionAccessRepository>();
        repository.HasAnyAsync().Returns(false);
        IReadOnlyList<RoleSectionAccessGrant>? seeded = null;
        await repository.SeedAsync(Arg.Do<IReadOnlyList<RoleSectionAccessGrant>>(g => seeded = g), Arg.Any<string?>());

        await new DefaultAdminAccessSeeder(repository).SeedIfEmptyAsync();

        Assert.Equal(DefaultAdminAccessSeeder.AllSections.Order(),
            seeded!.Where(g => g.RoleName == AdminRoles.SuperAdmin).Select(g => g.SectionKey).Order());
        foreach (var (role, sections) in DefaultAdminAccessSeeder.DefaultGrants)
            Assert.Equal(sections.Order(), seeded!.Where(g => g.RoleName == role).Select(g => g.SectionKey).Order());
    }

    // A populated table keeps what admins set on Role settings. Only Super Admin is topped up.
    [Fact]
    public async Task SeedIfEmpty_OnAPopulatedTable_WritesSuperAdminOnly()
    {
        var repository = Substitute.For<IAdminSectionAccessRepository>();
        repository.HasAnyAsync().Returns(true);
        IReadOnlyList<RoleSectionAccessGrant>? seeded = null;
        await repository.SeedAsync(Arg.Do<IReadOnlyList<RoleSectionAccessGrant>>(g => seeded = g), Arg.Any<string?>());

        await new DefaultAdminAccessSeeder(repository).SeedIfEmptyAsync();

        Assert.All(seeded!, g => Assert.Equal(AdminRoles.SuperAdmin, g.RoleName));
    }
}
