using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Persistence.Configurations;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Persistence;

// Pins which entities opt out of PortalDbContext's automatic audit through the
// ExcludeFromAutoAudit model annotation, so a future entity added to this exclusion list is a
// visible diff here rather than a silent, unreviewed change to what gets audited. Reading
// ctx.Model builds the model in memory; no database is contacted.
public sealed class AutoAuditAnnotationTests
{
    private static PortalDbContext BuildContext()
    {
        var options = new DbContextOptionsBuilder<PortalDbContext>()
            .UseNpgsql("Host=localhost;Database=model-only")
            .Options;

        return new PortalDbContext(options, Substitute.For<ICurrentUserService>());
    }

    [Fact]
    public void ProtectedKey_IsExcluded()
    {
        using var ctx = BuildContext();
        var entityType = ctx.Model.FindEntityType(typeof(DfE.CheckPerformanceData.Persistence.Entities.ProtectedKey))!;

        Assert.True(entityType.IsExcludedFromAutoAudit());
    }

    [Fact]
    public void NotifyServiceSettingsRow_IsExcluded()
    {
        using var ctx = BuildContext();
        var entityType = ctx.Model.FindEntityType(typeof(DfE.CheckPerformanceData.Persistence.Entities.NotifyServiceSettingsRow))!;

        Assert.True(entityType.IsExcludedFromAutoAudit());
    }

    [Fact]
    public void EmailLogEntry_IsExcluded()
    {
        using var ctx = BuildContext();
        var entityType = ctx.Model.FindEntityType(typeof(DfE.CheckPerformanceData.Persistence.Entities.EmailLogEntry))!;

        Assert.True(entityType.IsExcludedFromAutoAudit());
    }

    [Fact]
    public void NoOtherEntityIsExcluded()
    {
        using var ctx = BuildContext();

        var excluded = ctx.Model.GetEntityTypes()
            .Where(e => e.IsExcludedFromAutoAudit())
            .Select(e => e.ClrType.Name)
            .OrderBy(n => n)
            .ToList();

        Assert.Equal(["EmailLogEntry", "NotifyServiceSettingsRow", "PageFollowerList", "ProtectedKey", "SubscriberToken"], excluded);
    }
}
