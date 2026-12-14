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
        builder.Property(x => x.MailingListId).HasColumnName("mailing_list_id");
        builder.Property(x => x.PageNodeVersionId).HasColumnName("page_node_version_id");
        builder.Property(x => x.EmailTemplateVersionId).HasColumnName("email_template_version_id");
        builder.Property(x => x.RuleKey).HasColumnName("rule_key").HasMaxLength(64);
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
        builder.Property(x => x.DeliveryNextCheckAtUtc)
            .HasColumnName("delivery_next_check_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.DeliveryReconciledAtUtc)
            .HasColumnName("delivery_reconciled_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.RecipientsPurgedAtUtc)
            .HasColumnName("recipients_purged_at_utc").HasColumnType("timestamp with time zone");

        builder.HasIndex(x => x.CreatedAtUtc).HasDatabaseName("ix_notification_sends_created_at_utc");
        builder.HasIndex(x => x.PageNodeId).HasDatabaseName("ix_notification_sends_page_node_id");

        // The version-deletion guard asks whether any send used a version before allowing it to be
        // removed; without this the check would be a full scan of every send ever made.
        builder.HasIndex(x => x.EmailTemplateVersionId)
            .HasDatabaseName("ix_notification_sends_email_template_version_id");

        // One announcement for each page version. A second "Publish and notify" for the same
        // version fails on this index inside its transaction, so nothing is published or queued
        // again. A stopped send does not count: the editor can announce that version again.
        builder.HasIndex(x => x.PageNodeVersionId)
            .HasDatabaseName("ux_notification_sends_page_node_version_announced")
            .IsUnique()
            .HasFilter("page_node_version_id IS NOT NULL AND cancelled_at_utc IS NULL");

        // The reconcile claim's index: sends still due a poll, oldest first. Partial, so it stays
        // small as reconciled history accumulates.
        builder.HasIndex(x => x.DeliveryNextCheckAtUtc)
            .HasDatabaseName("ix_notification_sends_delivery_due")
            .HasFilter("delivery_reconciled_at_utc IS NULL");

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
        builder.Property(x => x.DeliveryStatusAtUtc)
            .HasColumnName("delivery_status_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.Attempts).HasColumnName("attempts");
        builder.Property(x => x.LastError).HasColumnName("last_error").HasMaxLength(1000);
        builder.Property(x => x.NextAttemptAtUtc)
            .HasColumnName("next_attempt_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.CreatedAtUtc)
            .HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.SentAtUtc)
            .HasColumnName("sent_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.ClaimedAtUtc)
            .HasColumnName("claimed_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.ClaimToken).HasColumnName("claim_token");
        builder.Property(x => x.Mocked).HasColumnName("mocked").HasDefaultValue(false);
        builder.Property(x => x.UnconfirmedClientReference)
            .HasColumnName("unconfirmed_client_reference").HasMaxLength(100);
        builder.Property(x => x.FirstFailedAtUtc)
            .HasColumnName("first_failed_at_utc").HasColumnType("timestamp with time zone");

        // All rows: the claim counts the claims of the last minute across every status.
        builder.HasIndex(x => x.ClaimedAtUtc, "ix_notification_send_recipients_claimed_at_utc");

        // In-progress rows only. The claim takes back a row whose lease has passed, and the settle
        // pass ends in-progress rows of stopped sends and erased subscribers. Without this partial
        // index, those statements would read the full claimed_at_utc index, which holds a row for
        // every email ever sent. Named, so EF keeps it apart from the index above on the same column.
        builder.HasIndex(x => x.ClaimedAtUtc, "ix_notification_send_recipients_sending")
            .HasFilter("status = 'Sending'");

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

        // The consecutive-temporary-failure rule's lookup: an address's recent rows, joined through
        // subscribers by email, ordered by when they were sent.
        builder.HasIndex(x => new { x.SubscriberId, x.SentAtUtc })
            .HasDatabaseName("ix_notification_send_recipients_subscriber_sent");

        // Emails-sent-over-time and the 30-day tile read by send time. Partial: unsent rows have
        // none.
        builder.HasIndex(x => x.SentAtUtc)
            .HasDatabaseName("ix_notification_send_recipients_sent_at_utc")
            .HasFilter("sent_at_utc IS NOT NULL");

        // SetNull, not Cascade: a subscriber row can be deleted (an erasure request today, a
        // future retention job later) without deleting the send history and statistics that
        // depended on it. A row with a null subscriber_id keeps its delivery outcome and carries
        // no personal data — see the entity's own comment.
        builder.HasOne(x => x.Subscriber)
            .WithMany()
            .HasForeignKey(x => x.SubscriberId)
            .HasConstraintName("fk_notification_send_recipients_subscribers")
            .OnDelete(DeleteBehavior.SetNull);
    }
}
