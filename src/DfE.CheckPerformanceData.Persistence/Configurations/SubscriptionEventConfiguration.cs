using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DfE.CheckPerformanceData.Persistence.Configurations;

internal sealed class SubscriptionEventConfiguration : IEntityTypeConfiguration<SubscriptionEvent>
{
    public void Configure(EntityTypeBuilder<SubscriptionEvent> builder)
    {
        builder.ToTable("subscription_events");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        builder.Property(x => x.Kind).HasColumnName("kind").IsRequired().HasMaxLength(10);
        builder.Property(x => x.Target).HasColumnName("target").IsRequired().HasMaxLength(10);
        builder.Property(x => x.SubscriberId).HasColumnName("subscriber_id");
        builder.Property(x => x.PageNodeId).HasColumnName("page_node_id");
        builder.Property(x => x.MailingListId).HasColumnName("mailing_list_id");
        builder.Property(x => x.Source).HasColumnName("source").IsRequired().HasMaxLength(20).HasDefaultValue("user");
        builder.Property(x => x.OccurredAtUtc)
            .HasColumnName("occurred_at_utc").HasColumnType("timestamp with time zone");

        // The growth-chart bucket queries filter/group on this alone.
        builder.HasIndex(x => x.OccurredAtUtc).HasDatabaseName("ix_subscription_events_occurred_at_utc");

        // The per-send unsubscribe-rate probe: "did this subscriber leave shortly after this send".
        builder.HasIndex(x => new { x.SubscriberId, x.OccurredAtUtc })
            .HasDatabaseName("ix_subscription_events_subscriber_occurred");
    }
}
