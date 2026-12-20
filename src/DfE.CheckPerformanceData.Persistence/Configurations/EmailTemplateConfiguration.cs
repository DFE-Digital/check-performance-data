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

        builder.HasXminRowVersion();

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
        builder.Property(x => x.ArchivedAtUtc)
            .HasColumnName("archived_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.ArchivedBy).HasColumnName("archived_by").HasMaxLength(200);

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
        builder.Property(x => x.PublishFromUtc)
            .HasColumnName("publish_from_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.PublishToUtc)
            .HasColumnName("publish_to_utc").HasColumnType("timestamp with time zone");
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
        builder.Property(x => x.DeletedAtUtc)
            .HasColumnName("deleted_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.DeletedBy).HasColumnName("deleted_by").HasMaxLength(200);

        builder.HasIndex(x => new { x.EmailTemplateId, x.VersionId })
            .HasDatabaseName("ux_email_template_versions_template_version")
            .IsUnique();

        // Resolving which version is live scans a template's windows; this keeps that scan indexed
        // rather than a full table scan per template.
        builder.HasIndex(x => new { x.EmailTemplateId, x.PublishFromUtc })
            .HasDatabaseName("ix_email_template_versions_template_window");

        // A version cannot end before it starts. ">=" rather than ">" lets a zero-length window —
        // two dates set in the same tick, which the migration backfilling this column from publish
        // history can produce — through; the application layer still requires a strict "later than".
        builder.ToTable("email_template_versions", t => t.HasCheckConstraint(
            "ck_email_template_versions_window",
            "publish_to_utc IS NULL OR (publish_from_utc IS NOT NULL AND publish_to_utc >= publish_from_utc)"));
    }
}

internal sealed class EmailTemplateEventConfiguration : IEntityTypeConfiguration<EmailTemplateEvent>
{
    public void Configure(EntityTypeBuilder<EmailTemplateEvent> builder)
    {
        builder.ToTable("email_template_events");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.EmailTemplateId).HasColumnName("email_template_id");
        builder.Property(x => x.OccurredAtUtc)
            .HasColumnName("occurred_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.Actor).HasColumnName("actor").HasMaxLength(200);
        builder.Property(x => x.Action).HasColumnName("action").IsRequired().HasMaxLength(40);
        builder.Property(x => x.Detail).HasColumnName("detail").HasMaxLength(1000);

        // The history page reads one template's events newest first.
        builder.HasIndex(x => new { x.EmailTemplateId, x.OccurredAtUtc })
            .HasDatabaseName("ix_email_template_events_template_time");

        builder.HasOne(x => x.EmailTemplate)
            .WithMany()
            .HasForeignKey(x => x.EmailTemplateId)
            .HasConstraintName("fk_email_template_events_email_templates")
            .OnDelete(DeleteBehavior.Cascade);
    }
}
