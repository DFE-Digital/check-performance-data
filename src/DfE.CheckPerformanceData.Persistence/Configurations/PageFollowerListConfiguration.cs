using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DfE.CheckPerformanceData.Persistence.Configurations;

internal sealed class PageFollowerListConfiguration : IEntityTypeConfiguration<PageFollowerList>
{
    public void Configure(EntityTypeBuilder<PageFollowerList> builder)
    {
        builder.ToTable("page_follower_lists");

        builder.HasXminRowVersion();

        builder.HasKey(x => x.PageNodeId);
        builder.Property(x => x.PageNodeId).HasColumnName("page_node_id").ValueGeneratedNever();
        builder.Property(x => x.Name).HasColumnName("name").IsRequired().HasMaxLength(ListNames.MaxLength);
        builder.Property(x => x.NameNormalised)
            .HasColumnName("name_normalised").IsRequired().HasMaxLength(ListNames.MaxLength);
        builder.Property(x => x.UpdatedAtUtc)
            .HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasMaxLength(200);

        // Two pages cannot store one name. The service also checks mailing list names and the
        // default names of other pages, which an index cannot do across tables.
        builder.HasIndex(x => x.NameNormalised)
            .HasDatabaseName("ux_page_follower_lists_name_normalised")
            .IsUnique();

        // The name means nothing without its page, so it goes when the page row goes.
        builder.HasOne<PageNode>()
            .WithMany()
            .HasForeignKey(x => x.PageNodeId)
            .HasConstraintName("fk_page_follower_lists_page_nodes")
            .OnDelete(DeleteBehavior.Cascade);

        // PageFollowerAdminService writes one explicit audit entry with the old and new name.
        builder.ExcludeFromAutoAudit();
    }
}
