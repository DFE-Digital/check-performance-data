using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DfE.CheckPerformanceData.Persistence.Configurations;

internal sealed class MailingListConfiguration : IEntityTypeConfiguration<MailingList>
{
    public void Configure(EntityTypeBuilder<MailingList> builder)
    {
        builder.ToTable("mailing_lists");

        builder.HasXminRowVersion();

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.Key).HasColumnName("key").IsRequired().HasMaxLength(Application.Notifications.MailingListKey.MaxLength);
        builder.Property(x => x.Name).HasColumnName("name").IsRequired().HasMaxLength(200);
        builder.Property(x => x.Description).HasColumnName("description").HasMaxLength(1000);
        builder.Property(x => x.IsActive).HasColumnName("is_active").HasDefaultValue(true);
        builder.Property(x => x.NameCollection)
            .HasColumnName("name_collection").HasConversion<string>().IsRequired().HasMaxLength(20)
            .HasDefaultValue(Application.Notifications.NameCollection.None);
        builder.Property(x => x.CreatedAtUtc)
            .HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.CreatedBy).HasColumnName("created_by").HasMaxLength(200);
        builder.Property(x => x.DeletedAtUtc)
            .HasColumnName("deleted_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.DeletedBy).HasColumnName("deleted_by").HasMaxLength(200);

        // A deleted list is hidden from every query. Code that must still see it (the key check in
        // CreateAsync, erasure of a person's data) says so with IgnoreQueryFilters().
        builder.HasQueryFilter(x => x.DeletedAtUtc == null);

        // The widget resolves a list by this key on every render, and two lists sharing one would
        // make which list a visitor joined depend on row order.
        builder.HasIndex(x => x.Key).HasDatabaseName("ux_mailing_lists_key").IsUnique();
    }
}
