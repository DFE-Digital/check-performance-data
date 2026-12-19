using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DfE.CheckPerformanceData.Persistence.Configurations;

internal sealed class ProtectedKeyConfiguration : IEntityTypeConfiguration<ProtectedKey>
{
    public void Configure(EntityTypeBuilder<ProtectedKey> builder)
    {
        builder.ToTable("protected_keys");
        builder.ExcludeFromAutoAudit();

        builder.HasKey(x => x.Purpose);
        builder.Property(x => x.Purpose).HasColumnName("purpose").HasMaxLength(100);
        builder.Property(x => x.ProtectedValue).HasColumnName("protected_value");
        builder.Property(x => x.CreatedAtUtc)
            .HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
    }
}
