using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DfE.CheckPerformanceData.Persistence.Configurations;

internal sealed class EmailLogEntryConfiguration : IEntityTypeConfiguration<EmailLogEntry>
{
    // Shared with EmailLog, which truncates to these before saving so an oversized value can never
    // make recording an email fail.
    internal const int SourceLength = 20;
    internal const int TemplateKeyLength = 60;
    internal const int RecipientLength = 320;
    internal const int SubjectLength = 500;
    internal const int TemplateIdLength = 100;
    internal const int ClientReferenceLength = 100;
    internal const int UnsubscribeUrlLength = 2000;
    internal const int OutcomeLength = 20;
    internal const int OutcomeDetailLength = 1000;
    internal const int NotifyMessageIdLength = 100;
    internal const int ResentByLength = 200;
    internal const int SentByLength = 200;
    internal const int DeliveryStatusLength = 50;

    public void Configure(EntityTypeBuilder<EmailLogEntry> builder)
    {
        builder.ToTable("email_log_entries");

        // The log is itself the record of what was sent, and one row per email would add an
        // audit_entries row per email — the high-volume shape the audit table has no purge for.
        builder.ExcludeFromAutoAudit();

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.CreatedAtUtc)
            .HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.Source).HasColumnName("source").IsRequired().HasMaxLength(SourceLength);
        builder.Property(x => x.TemplateKey)
            .HasColumnName("template_key").IsRequired().HasMaxLength(TemplateKeyLength);
        builder.Property(x => x.Recipient)
            .HasColumnName("recipient").IsRequired().HasMaxLength(RecipientLength);
        builder.Property(x => x.Subject).HasColumnName("subject").IsRequired().HasMaxLength(SubjectLength);
        builder.Property(x => x.TemplateId).HasColumnName("template_id").HasMaxLength(TemplateIdLength);
        builder.Property(x => x.PersonalisationJson)
            .HasColumnName("personalisation").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.ClientReference)
            .HasColumnName("client_reference").HasMaxLength(ClientReferenceLength);
        builder.Property(x => x.UnsubscribeUrl)
            .HasColumnName("unsubscribe_url").HasMaxLength(UnsubscribeUrlLength);
        builder.Property(x => x.Outcome).HasColumnName("outcome").IsRequired().HasMaxLength(OutcomeLength);
        builder.Property(x => x.OutcomeDetail)
            .HasColumnName("outcome_detail").HasMaxLength(OutcomeDetailLength);
        builder.Property(x => x.NotifyMessageId)
            .HasColumnName("notify_message_id").HasMaxLength(NotifyMessageIdLength);
        builder.Property(x => x.ResentAtUtc)
            .HasColumnName("resent_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.ResentBy).HasColumnName("resent_by").HasMaxLength(ResentByLength);
        builder.Property(x => x.SentBy).HasColumnName("sent_by").HasMaxLength(SentByLength);
        builder.Property(x => x.DeliveryStatus)
            .HasColumnName("delivery_status").HasMaxLength(DeliveryStatusLength);
        builder.Property(x => x.DeliveryStatusAtUtc)
            .HasColumnName("delivery_status_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.ResendOfId).HasColumnName("resend_of_id");
        builder.Property(x => x.ConfirmTokenId).HasColumnName("confirm_token_id");

        // Deleting the original must neither delete nor block the resend; it just loses the link.
        builder.HasOne<EmailLogEntry>()
            .WithMany()
            .HasForeignKey(x => x.ResendOfId)
            .OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(x => x.ResendOfId).HasDatabaseName("ix_email_log_entries_resend_of_id");

        // The log page reads newest first, with or without a status filter.
        builder.HasIndex(x => x.CreatedAtUtc)
            .HasDatabaseName("ix_email_log_entries_created_at_utc")
            .IsDescending(true);
        builder.HasIndex(x => new { x.Outcome, x.CreatedAtUtc })
            .HasDatabaseName("ix_email_log_entries_outcome_created_at_utc");

        // Erasure deletes every row for one address.
        builder.HasIndex(x => x.Recipient).HasDatabaseName("ix_email_log_entries_recipient");

        // The delivery status reconciler updates rows by Notify's message id, and ends the rows of
        // one send by its client reference (the send id). Without these, each pass reads the log.
        builder.HasIndex(x => x.NotifyMessageId).HasDatabaseName("ix_email_log_entries_notify_message_id");
        builder.HasIndex(x => x.ClientReference).HasDatabaseName("ix_email_log_entries_client_reference");
    }
}
