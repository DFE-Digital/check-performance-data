using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DfE.CheckPerformanceData.Persistence.Configurations;

internal sealed class NotifyServiceSettingsRowConfiguration : IEntityTypeConfiguration<NotifyServiceSettingsRow>
{
    public void Configure(EntityTypeBuilder<NotifyServiceSettingsRow> builder)
    {
        builder.ToTable("notify_service_settings", t => t.HasCheckConstraint("ck_notify_service_settings_single_row", "id = 1"));
        builder.ExcludeFromAutoAudit();

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();

        builder.Property(x => x.ApiKeyProtected).HasColumnName("api_key_protected");
        builder.Property(x => x.ApiKeyName).HasColumnName("api_key_name").HasMaxLength(255);
        builder.Property(x => x.ApiKeyLast4).HasColumnName("api_key_last4").HasMaxLength(4).IsFixedLength();
        builder.Property(x => x.ApiKeySetAtUtc).HasColumnName("api_key_set_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.ApiKeySetBy).HasColumnName("api_key_set_by").HasMaxLength(256);

        builder.Property(x => x.GenericEmailTemplateId).HasColumnName("generic_email_template_id").HasColumnType("uuid");
        builder.Property(x => x.ReplyToId).HasColumnName("reply_to_id").HasColumnType("uuid");

        builder.Property(x => x.SendingEnabled).HasColumnName("sending_enabled").HasDefaultValue(false);
        builder.Property(x => x.OutboxPausedUntilUtc)
            .HasColumnName("outbox_paused_until_utc").HasColumnType("timestamp with time zone");

        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.UpdatedBy).HasColumnName("updated_by").HasMaxLength(256);

        // A real optimistic-concurrency token: EF includes the value it loaded in the UPDATE's
        // WHERE clause, so two admins saving at once can never silently overwrite one another —
        // the second save affects zero rows and NotifyServiceSettingsStore reports a conflict.
        builder.Property(x => x.Version).HasColumnName("version").HasDefaultValue(0).IsConcurrencyToken();

        // The one row every save updates — never inserted at runtime, so there is no insert race
        // to guard against.
        builder.HasData(new NotifyServiceSettingsRow { Id = 1, SendingEnabled = false, Version = 0 });
    }
}
