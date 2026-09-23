using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DfE.CheckPerformanceData.Persistence.Configurations;

internal sealed class NotificationRateLimitConfiguration : IEntityTypeConfiguration<NotificationRateLimit>
{
    public void Configure(EntityTypeBuilder<NotificationRateLimit> builder)
    {
        builder.ToTable("notification_rate_limits");

        builder.HasKey(x => x.Key);
        builder.Property(x => x.Key).HasColumnName("key").HasMaxLength(200);
        builder.Property(x => x.WindowStartUtc)
            .HasColumnName("window_start_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.Count).HasColumnName("count");

        // Lets the retention job clear expired windows without scanning the table.
        builder.HasIndex(x => x.WindowStartUtc).HasDatabaseName("ix_notification_rate_limits_window");
    }
}
