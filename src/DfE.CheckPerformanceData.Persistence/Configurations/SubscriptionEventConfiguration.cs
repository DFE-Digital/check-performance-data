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

        // The same probe's actual predicate also matches on page and kind/target: without
        // page_node_id in the index, that correlated EXISTS falls back to fetching every one of a
        // subscriber's events (any page, any list) to filter in the executor rather than the index,
        // which is what made the unsubscribe-rate read miss its budget on a quarter-million-row
        // corpus. Partial, so it stays small — only "Removed" "Page" events with a page can ever be
        // read by the probe (§4.5 D5's out-of-scope MailingList case is a decision, not a bug).
        builder.HasIndex(x => new { x.SubscriberId, x.PageNodeId, x.OccurredAtUtc })
            .HasDatabaseName("ix_subscription_events_removed_page_lookup")
            .HasFilter("kind = 'Removed' AND target = 'Page'");
    }
}
