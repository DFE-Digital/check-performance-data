using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DfE.CheckPerformanceData.Persistence.Configurations;

internal sealed class PageSubscriptionConfiguration : IEntityTypeConfiguration<PageSubscription>
{
    public void Configure(EntityTypeBuilder<PageSubscription> builder)
    {
        builder.ToTable("page_subscriptions");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.SubscriberId).HasColumnName("subscriber_id");
        builder.Property(x => x.PageNodeId).HasColumnName("page_node_id");
        builder.Property(x => x.CreatedAtUtc)
            .HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.FirstName).HasColumnName("first_name").HasMaxLength(50).IsPersonalData();
        builder.Property(x => x.LastName).HasColumnName("last_name").HasMaxLength(50).IsPersonalData();

        // Following the same page twice is the same thing as following it once. Enforced here rather
        // than by a read-then-insert, which races with a double-submitted form.
        builder.HasIndex(x => new { x.SubscriberId, x.PageNodeId })
            .HasDatabaseName("ux_page_subscriptions_subscriber_page")
            .IsUnique();

        // The count behind "Publish and notify N subscribers", and the audience query itself.
        builder.HasIndex(x => x.PageNodeId).HasDatabaseName("ix_page_subscriptions_page_node_id");

        builder.HasOne(x => x.Subscriber)
            .WithMany(s => s.PageSubscriptions)
            .HasForeignKey(x => x.SubscriberId)
            .HasConstraintName("fk_page_subscriptions_subscribers")
            .OnDelete(DeleteBehavior.Cascade);

        // No navigation property: PageNode is soft-deleted behind a query filter, and a required
        // reference would hide the subscriptions of a deleted page from EF while their rows still
        // existed. Restrict rather than Cascade so a page cannot be hard-deleted out from under the
        // record that people were following it.
        builder.HasOne<PageNode>()
            .WithMany()
            .HasForeignKey(x => x.PageNodeId)
            .HasConstraintName("fk_page_subscriptions_page_nodes")
            .OnDelete(DeleteBehavior.Restrict);
    }
}
