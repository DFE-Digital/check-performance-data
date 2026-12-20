using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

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
        builder.Property(x => x.Subject).HasColumnName("subject").IsRequired().HasMaxLength(Application.Notifications.NotificationSubject.MaxLength);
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
        // The sends still open: the summary gather looks for finished ones on every pass.
        builder.HasIndex(x => x.CreatedAtUtc, "ix_notification_sends_open")
            .HasFilter("completed_at_utc IS NULL AND cancelled_at_utc IS NULL");
        // The settle looks at every send not yet finished, stopped ones included, on each drain
        // pass to find drained sends. Without this index it reads every send.
        builder.HasIndex(x => x.Id, "ix_notification_sends_incomplete")
            .HasFilter("completed_at_utc IS NULL");
        // The settle also looks at every stopped send on each pass, to end rows left waiting on
        // one. Stopped sends are few, so the index stays small.
        builder.HasIndex(x => x.Id, "ix_notification_sends_stopped")
            .HasFilter("cancelled_at_utc IS NOT NULL");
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

        // The reconcile claim's index: sends still due a poll, in the claim's own order (never
        // checked first, then by due time, then oldest), so the claim reads only the rows it takes.
        // Partial, so it stays small as reconciled history accumulates.
        builder.HasIndex(x => new { x.DeliveryNextCheckAtUtc, x.CreatedAtUtc })
            .HasDatabaseName("ix_notification_sends_delivery_due")
            .HasNullSortOrder(NullSortOrder.NullsFirst, NullSortOrder.NullsLast)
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
        builder.Property(x => x.SentToEmail)
            .HasColumnName("sent_to_email").HasMaxLength(320).IsPersonalData();
        builder.Property(x => x.FirstFailedAtUtc)
            .HasColumnName("first_failed_at_utc").HasColumnType("timestamp with time zone");

        // All rows: the claim counts the claims of the last minute across every status.
        builder.HasIndex(x => x.ClaimedAtUtc, "ix_notification_send_recipients_claimed_at_utc");

        // In-progress rows only. The settle pass ends in-progress rows of stopped sends and erased
        // subscribers, and the claim can take back a row whose lease has passed. Without this partial
        // index, those statements would read the full claimed_at_utc index, which holds a row for
        // every email ever sent. Named, so EF keeps it apart from the index above on the same column.
        builder.HasIndex(x => x.ClaimedAtUtc, "ix_notification_send_recipients_sending")
            .HasFilter("status = 'Sending'");

        // One row per person per send. Makes the fan-out re-runnable: a retry of the row-writing
        // step cannot double up an audience.
        builder.HasIndex(x => new { x.NotificationSendId, x.SubscriberId })
            .HasDatabaseName("ux_notification_send_recipients_send_subscriber")
            .IsUnique();

        // Pending rows only, by next attempt time. Partial, so a statement that looks for waiting
        // rows does not read the rows of completed sends. The claim reads waiting rows through
        // the in-flight created_at_utc index below, which gives the claim its order.
        builder.HasIndex(x => new { x.Status, x.NextAttemptAtUtc })
            .HasDatabaseName("ix_notification_send_recipients_claimable")
            .HasFilter("status = 'Pending'");

        // Rows still waiting or being sent, by send. The settle asks, for each open send, whether
        // any such row is left. Without this index that check reads every row of the table.
        builder.HasIndex(x => x.NotificationSendId, "ix_notification_send_recipients_in_flight")
            .HasFilter("status IN ('Pending', 'Sending')");

        // The claim's index: rows still waiting or being sent, oldest first. The claim takes the
        // waiting rows and the in-progress rows whose lease has passed in one statement, ordered
        // by created_at_utc with a LIMIT. This one index holds both kinds of row in that order, so
        // the claim reads the oldest rows and stops. It does not read every waiting row and sort
        // them inside its lock. Named, so EF keeps it apart from any other index on the column.
        builder.HasIndex(x => x.CreatedAtUtc, "ix_notification_send_recipients_in_flight_created_at")
            .HasFilter("status IN ('Pending', 'Sending')");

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

internal sealed class NotificationDigestItemConfiguration : IEntityTypeConfiguration<NotificationDigestItem>
{
    public void Configure(EntityTypeBuilder<NotificationDigestItem> builder)
    {
        builder.ToTable("notification_digest_items");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.NotificationSendId).HasColumnName("notification_send_id");
        builder.Property(x => x.PageSubscriptionId).HasColumnName("page_subscription_id");
        builder.Property(x => x.DigestRecipientId).HasColumnName("digest_recipient_id");
        builder.Property(x => x.CreatedAtUtc)
            .HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");

        // A person is held at most once for a send, so a re-run of the enqueue step cannot double
        // an item. It is also the index the foreign key to the subscription uses.
        builder.HasIndex(x => new { x.PageSubscriptionId, x.NotificationSendId })
            .HasDatabaseName("ux_notification_digest_items_subscription_send")
            .IsUnique();

        // The gather reads the items nobody has gathered yet, and the send reads whether any are
        // left. Partial, so it stays small once items are gathered.
        builder.HasIndex(x => x.NotificationSendId)
            .HasDatabaseName("ix_notification_digest_items_ungathered")
            .HasFilter("digest_recipient_id IS NULL");

        // Deleting a send, and the foreign key check on it, look up items by send. The partial
        // index above holds only ungathered items, so it cannot serve them.
        builder.HasIndex(x => x.NotificationSendId, "ix_notification_digest_items_notification_send_id");

        // The purge of a summary's recipient rows deletes through this key.
        builder.HasIndex(x => x.DigestRecipientId)
            .HasDatabaseName("ix_notification_digest_items_digest_recipient_id");

        builder.HasOne(x => x.NotificationSend)
            .WithMany()
            .HasForeignKey(x => x.NotificationSendId)
            .HasConstraintName("fk_notification_digest_items_sends")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.PageSubscription)
            .WithMany()
            .HasForeignKey(x => x.PageSubscriptionId)
            .HasConstraintName("fk_notification_digest_items_page_subscriptions")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.DigestRecipient)
            .WithMany()
            .HasForeignKey(x => x.DigestRecipientId)
            .HasConstraintName("fk_notification_digest_items_recipients")
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class NotificationDigestRunConfiguration : IEntityTypeConfiguration<NotificationDigestRun>
{
    public void Configure(EntityTypeBuilder<NotificationDigestRun> builder)
    {
        builder.ToTable("notification_digest_runs");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.Cadence).HasColumnName("cadence").IsRequired().HasMaxLength(20);
        builder.Property(x => x.PeriodDate).HasColumnName("period_date").HasColumnType("date");
        builder.Property(x => x.CreatedAtUtc)
            .HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.NotificationSendId).HasColumnName("notification_send_id");

        builder.HasIndex(x => new { x.Cadence, x.PeriodDate })
            .HasDatabaseName("ux_notification_digest_runs_cadence_period")
            .IsUnique();
    }
}
