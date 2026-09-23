using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DfE.CheckPerformanceData.Persistence.Configurations;

internal sealed class NotificationSendConfiguration : IEntityTypeConfiguration<NotificationSend>
{
    public void Configure(EntityTypeBuilder<NotificationSend> builder)
    {
        builder.ToTable("notification_sends");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.Kind).HasColumnName("kind").IsRequired().HasMaxLength(40);
        builder.Property(x => x.PageNodeId).HasColumnName("page_node_id");
        builder.Property(x => x.EmailTemplateVersionId).HasColumnName("email_template_version_id");
        builder.Property(x => x.Subject).HasColumnName("subject").IsRequired().HasMaxLength(500);
        builder.Property(x => x.CreatedAtUtc)
            .HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.CreatedBy).HasColumnName("created_by").HasMaxLength(200);
        builder.Property(x => x.RecipientCount).HasColumnName("recipient_count");
        builder.Property(x => x.CancelledAtUtc)
            .HasColumnName("cancelled_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.CancelledBy).HasColumnName("cancelled_by").HasMaxLength(200);
        builder.Property(x => x.CompletedAtUtc)
            .HasColumnName("completed_at_utc").HasColumnType("timestamp with time zone");

        builder.HasIndex(x => x.CreatedAtUtc).HasDatabaseName("ix_notification_sends_created_at_utc");
        builder.HasIndex(x => x.PageNodeId).HasDatabaseName("ix_notification_sends_page_node_id");

        builder.HasMany(x => x.Recipients)
            .WithOne(r => r.NotificationSend)
            .HasForeignKey(r => r.NotificationSendId)
            .HasConstraintName("fk_notification_send_recipients_sends")
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class NotificationSendRecipientConfiguration
    : IEntityTypeConfiguration<NotificationSendRecipient>
{
    public void Configure(EntityTypeBuilder<NotificationSendRecipient> builder)
    {
        builder.ToTable("notification_send_recipients");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.NotificationSendId).HasColumnName("notification_send_id");
        builder.Property(x => x.SubscriberId).HasColumnName("subscriber_id");
        builder.Property(x => x.Status).HasColumnName("status").IsRequired().HasMaxLength(20);
        builder.Property(x => x.SkipReason).HasColumnName("skip_reason").HasMaxLength(40);
        builder.Property(x => x.NotifyMessageId).HasColumnName("notify_message_id").HasMaxLength(100);
        builder.Property(x => x.DeliveryStatus).HasColumnName("delivery_status").HasMaxLength(40);
        builder.Property(x => x.Attempts).HasColumnName("attempts");
        builder.Property(x => x.LastError).HasColumnName("last_error").HasMaxLength(1000);
        builder.Property(x => x.NextAttemptAtUtc)
            .HasColumnName("next_attempt_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.CreatedAtUtc)
            .HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.SentAtUtc)
            .HasColumnName("sent_at_utc").HasColumnType("timestamp with time zone");

        // One row per person per send. Makes the fan-out re-runnable: a retry of the row-writing
        // step cannot double up an audience.
        builder.HasIndex(x => new { x.NotificationSendId, x.SubscriberId })
            .HasDatabaseName("ux_notification_send_recipients_send_subscriber")
            .IsUnique();

        // The claim query's index: pending rows, oldest first. Partial, so it stays small as the
        // table fills with completed sends.
        builder.HasIndex(x => new { x.Status, x.NextAttemptAtUtc })
            .HasDatabaseName("ix_notification_send_recipients_claimable")
            .HasFilter("status = 'Pending'");

        builder.HasIndex(x => x.NotifyMessageId)
            .HasDatabaseName("ix_notification_send_recipients_notify_message_id");

        builder.HasOne(x => x.Subscriber)
            .WithMany()
            .HasForeignKey(x => x.SubscriberId)
            .HasConstraintName("fk_notification_send_recipients_subscribers")
            .OnDelete(DeleteBehavior.Cascade);
    }
}
