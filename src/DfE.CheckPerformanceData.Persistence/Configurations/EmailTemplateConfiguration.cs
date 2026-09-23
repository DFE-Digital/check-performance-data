using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DfE.CheckPerformanceData.Persistence.Configurations;

internal sealed class EmailTemplateConfiguration : IEntityTypeConfiguration<EmailTemplate>
{
    public void Configure(EntityTypeBuilder<EmailTemplate> builder)
    {
        builder.ToTable("email_templates");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.Key).HasColumnName("key").IsRequired().HasMaxLength(100);
        builder.Property(x => x.Name).HasColumnName("name").IsRequired().HasMaxLength(200);
        builder.Property(x => x.Description).HasColumnName("description").HasMaxLength(1000);
        builder.Property(x => x.Trigger).HasColumnName("trigger").IsRequired().HasMaxLength(32)
            .HasDefaultValue(EmailTemplateTriggers.PagePublished);
        builder.Property(x => x.CreatedAtUtc)
            .HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.CreatedBy).HasColumnName("created_by").HasMaxLength(200);
        builder.Property(x => x.UpdatedAtUtc)
            .HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasMaxLength(200);

        // The code asks for a template by key, so two sharing one would make which words get sent
        // depend on row order.
        builder.HasIndex(x => x.Key).HasDatabaseName("ux_email_templates_key").IsUnique();

        builder.HasMany(x => x.Versions)
            .WithOne(v => v.EmailTemplate)
            .HasForeignKey(v => v.EmailTemplateId)
            .HasConstraintName("fk_email_template_versions_email_templates")
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class EmailTemplateVersionConfiguration : IEntityTypeConfiguration<EmailTemplateVersion>
{
    public void Configure(EntityTypeBuilder<EmailTemplateVersion> builder)
    {
        builder.ToTable("email_template_versions");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.EmailTemplateId).HasColumnName("email_template_id");
        builder.Property(x => x.VersionId).HasColumnName("version_id");
        builder.Property(x => x.IsPublished).HasColumnName("is_published");
        builder.Property(x => x.Subject).HasColumnName("subject").IsRequired().HasMaxLength(500);
        builder.Property(x => x.Body).HasColumnName("body").IsRequired();
        builder.Property(x => x.MinorVersion).HasColumnName("minor_version").HasDefaultValue(0);
        builder.Property(x => x.CreatedAtUtc)
            .HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.CreatedBy).HasColumnName("created_by").HasMaxLength(200);
        builder.Property(x => x.UpdatedAtUtc)
            .HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasMaxLength(200);
        builder.Property(x => x.PublishedAtUtc)
            .HasColumnName("published_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.PublishedBy).HasColumnName("published_by").HasMaxLength(200);

        builder.HasIndex(x => new { x.EmailTemplateId, x.VersionId })
            .HasDatabaseName("ux_email_template_versions_template_version")
            .IsUnique();

        // At most one published version per template, enforced at the database rather than by the
        // service that sets it. Two published versions would make which words get sent depend on
        // row order, and a partial unique index is the only way to say "at most one true" in
        // Postgres.
        builder.HasIndex(x => x.EmailTemplateId)
            .HasDatabaseName("ux_email_template_versions_one_published")
            .IsUnique()
            .HasFilter("is_published");
    }
}
