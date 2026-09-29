using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DfE.CheckPerformanceData.Persistence.Configurations;

// Lets an entity's own configuration say, next to the columns it describes, that the automatic
// audit in PortalDbContext.CollectAuditEntries must never write a row for it — rather than that
// decision living as a growing list of type checks somewhere else in the DbContext, away from the
// schema it's protecting. An entity whose changes must be audited without its value (a stored
// secret, a generated key) writes its own explicit AuditEntry alongside the change instead.
//
// IsPersonalData is the same idea at column granularity: the row itself is still worth auditing
// (who created or changed it, and when), but the value of a marked property must never be written
// to the immutable table. CollectAuditEntries substitutes a fixed marker for it — in NewValues,
// OldValues, and (for a Modified entity) ChangedColumns still names the property, so the audit
// keeps saying which column changed without ever holding what it changed to or from.
public static class AutoAuditAnnotations
{
    private const string ExcludedFromAutoAuditAnnotation = "Cpd:ExcludedFromAutoAudit";
    private const string PersonalDataAnnotation = "Cpd:PersonalData";

    /// <summary>Substituted for the real value of any property marked <see cref="IsPersonalData"/>
    /// when the automatic audit serialises it.</summary>
    public const string RedactedValue = "[personal data]";

    public static EntityTypeBuilder<TEntity> ExcludeFromAutoAudit<TEntity>(this EntityTypeBuilder<TEntity> builder)
        where TEntity : class
    {
        builder.Metadata.SetAnnotation(ExcludedFromAutoAuditAnnotation, true);
        return builder;
    }

    public static bool IsExcludedFromAutoAudit(this IReadOnlyEntityType entityType) =>
        entityType.FindAnnotation(ExcludedFromAutoAuditAnnotation)?.Value is true;

    public static PropertyBuilder<TProperty> IsPersonalData<TProperty>(this PropertyBuilder<TProperty> builder)
    {
        builder.Metadata.SetAnnotation(PersonalDataAnnotation, true);
        return builder;
    }

    public static bool IsPersonalData(this IReadOnlyProperty property) =>
        property.FindAnnotation(PersonalDataAnnotation)?.Value is true;
}
