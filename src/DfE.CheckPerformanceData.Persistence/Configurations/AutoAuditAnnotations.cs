using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DfE.CheckPerformanceData.Persistence.Configurations;

// Lets an entity's own configuration say, next to the columns it describes, that the automatic
// audit in PortalDbContext.CollectAuditEntries must never write a row for it — rather than that
// decision living as a growing list of type checks somewhere else in the DbContext, away from the
// schema it's protecting. An entity whose changes must be audited without its value (a stored
// secret, a generated key) writes its own explicit AuditEntry alongside the change instead.
public static class AutoAuditAnnotations
{
    private const string ExcludedFromAutoAuditAnnotation = "Cpd:ExcludedFromAutoAudit";

    public static EntityTypeBuilder<TEntity> ExcludeFromAutoAudit<TEntity>(this EntityTypeBuilder<TEntity> builder)
        where TEntity : class
    {
        builder.Metadata.SetAnnotation(ExcludedFromAutoAuditAnnotation, true);
        return builder;
    }

    public static bool IsExcludedFromAutoAudit(this IReadOnlyEntityType entityType) =>
        entityType.FindAnnotation(ExcludedFromAutoAuditAnnotation)?.Value is true;
}
