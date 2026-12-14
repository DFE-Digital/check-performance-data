using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DfE.CheckPerformanceData.Persistence.Configurations;

internal sealed class ListSubscriptionConfiguration : IEntityTypeConfiguration<ListSubscription>
{
    public void Configure(EntityTypeBuilder<ListSubscription> builder)
    {
        builder.ToTable("list_subscriptions");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.SubscriberId).HasColumnName("subscriber_id");
        builder.Property(x => x.MailingListId).HasColumnName("mailing_list_id");
        builder.Property(x => x.CreatedAtUtc)
            .HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.FirstName).HasColumnName("first_name").HasMaxLength(50).IsPersonalData();
        builder.Property(x => x.LastName).HasColumnName("last_name").HasMaxLength(50).IsPersonalData();
        builder.Property(x => x.SourcePageNodeId).HasColumnName("source_page_node_id");

        // Matches the filter on MailingList, so a membership of a deleted list is hidden with it.
        // Erasure and merging two rows of one person use IgnoreQueryFilters() to reach every row.
        builder.HasQueryFilter(x => x.MailingList.DeletedAtUtc == null);

        builder.HasIndex(x => new { x.SubscriberId, x.MailingListId })
            .HasDatabaseName("ux_list_subscriptions_subscriber_list")
            .IsUnique();

        builder.HasIndex(x => x.MailingListId)
            .HasDatabaseName("ix_list_subscriptions_mailing_list_id");

        builder.HasOne(x => x.Subscriber)
            .WithMany(s => s.ListSubscriptions)
            .HasForeignKey(x => x.SubscriberId)
            .HasConstraintName("fk_list_subscriptions_subscribers")
            .OnDelete(DeleteBehavior.Cascade);

        // Restrict: closing a list is the supported way to retire it. Deleting one would destroy the
        // record of who asked to be on it, which is the one thing a mailing list exists to hold.
        builder.HasOne(x => x.MailingList)
            .WithMany(l => l.Subscriptions)
            .HasForeignKey(x => x.MailingListId)
            .HasConstraintName("fk_list_subscriptions_mailing_lists")
            .OnDelete(DeleteBehavior.Restrict);
    }
}
