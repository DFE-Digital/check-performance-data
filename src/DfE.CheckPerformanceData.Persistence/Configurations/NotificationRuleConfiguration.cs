using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DfE.CheckPerformanceData.Persistence.Configurations;

internal sealed class NotificationRuleConfiguration : IEntityTypeConfiguration<NotificationRule>
{
    public void Configure(EntityTypeBuilder<NotificationRule> builder)
    {
        builder.ToTable("notification_rules");

        builder.HasXminRowVersion();

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.Key).HasColumnName("key").IsRequired().HasMaxLength(64);
        builder.Property(x => x.Name).HasColumnName("name").IsRequired().HasMaxLength(200);
        builder.Property(x => x.Trigger).HasColumnName("trigger").IsRequired().HasMaxLength(32);

        // Not nullable: Postgres treats NULLs as distinct in a unique index, so a nullable
        // "everywhere" would let two site-wide rules coexist instead of conflicting.
        builder.Property(x => x.ScopePathPrefix).HasColumnName("scope_path_prefix")
            .IsRequired().HasMaxLength(2048).HasDefaultValue(string.Empty);

        // As long as the list key it names, or a rule for a list with a long key cannot be saved.
        builder.Property(x => x.ScopeListKey).HasColumnName("scope_list_key")
            .IsRequired().HasMaxLength(Application.Notifications.MailingListKey.MaxLength)
            .HasDefaultValue(string.Empty);

        builder.Property(x => x.EmailTemplateKey).HasColumnName("email_template_key")
            .IsRequired().HasMaxLength(64);
        builder.Property(x => x.Audience).HasColumnName("audience").IsRequired().HasMaxLength(32);
        builder.Property(x => x.IsEnabled).HasColumnName("is_enabled");
        builder.Property(x => x.CreatedAtUtc)
            .HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.CreatedBy).HasColumnName("created_by").HasMaxLength(200);
        builder.Property(x => x.UpdatedAtUtc)
            .HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasMaxLength(200);

        builder.HasIndex(x => x.Key).HasDatabaseName("ux_notification_rules_key").IsUnique();

        builder.HasIndex(x => new { x.Trigger, x.IsEnabled })
            .HasDatabaseName("ix_notification_rules_trigger_enabled");

        // At most one enabled rule per (trigger, page scope, list scope). A broken-but-enabled rule still occupies
        // its scope on purpose — the administrator fixes or turns it off, rather than stacking a
        // second rule on top of a rule that is not working.
        builder.HasIndex(x => new { x.Trigger, x.ScopePathPrefix, x.ScopeListKey })
            .HasDatabaseName("ux_notification_rules_enabled_scope")
            .IsUnique()
            .HasFilter("is_enabled");
    }
}
