using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DfE.CheckPerformanceData.Persistence.Configurations;

internal sealed class SubscriberTokenConfiguration : IEntityTypeConfiguration<SubscriberToken>
{
    public void Configure(EntityTypeBuilder<SubscriberToken> builder)
    {
        builder.ToTable("subscriber_tokens");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.SubscriberId).HasColumnName("subscriber_id");
        builder.Property(x => x.EmailNormalised)
            .HasColumnName("email_normalised").IsRequired().HasMaxLength(320).IsPersonalData();
        builder.Property(x => x.TokenHash)
            .HasColumnName("token_hash").IsRequired().HasMaxLength(128);
        builder.Property(x => x.Scope).HasColumnName("scope").IsRequired().HasMaxLength(30);
        builder.Property(x => x.PageNodeId).HasColumnName("page_node_id");
        builder.Property(x => x.MailingListId).HasColumnName("mailing_list_id");
        builder.Property(x => x.CreatedAtUtc)
            .HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.EmailedAtUtc)
            .HasColumnName("emailed_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.EmailFailedAtUtc)
            .HasColumnName("email_failed_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.UsedAtUtc)
            .HasColumnName("used_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.RevokedAtUtc)
            .HasColumnName("revoked_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.ExpiresAtUtc)
            .HasColumnName("expires_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.PendingFirstName)
            .HasColumnName("pending_first_name").HasMaxLength(50).IsPersonalData();
        builder.Property(x => x.PendingLastName)
            .HasColumnName("pending_last_name").HasMaxLength(50).IsPersonalData();
        builder.Property(x => x.PendingSourcePageNodeId).HasColumnName("pending_source_page_node_id");

        // Unique, not merely indexed: the hash is the identity of the capability, and two rows
        // sharing one would make which subscription a click unsubscribes depend on row order.
        builder.HasIndex(x => x.TokenHash)
            .HasDatabaseName("ux_subscriber_tokens_token_hash")
            .IsUnique();

        // The daily purge finds expired rows by this column.
        builder.HasIndex(x => x.ExpiresAtUtc)
            .HasDatabaseName("ix_subscriber_tokens_expires_at_utc");

        builder.HasIndex(x => x.SubscriberId)
            .HasDatabaseName("ix_subscriber_tokens_subscriber_id");

        // An erasure removes every token sent to the erased address by this column.
        builder.HasIndex(x => x.EmailNormalised)
            .HasDatabaseName("ix_subscriber_tokens_email_normalised");

        builder.HasOne(x => x.Subscriber)
            .WithMany(s => s.Tokens)
            .HasForeignKey(x => x.SubscriberId)
            .HasConstraintName("fk_subscriber_tokens_subscribers")
            .OnDelete(DeleteBehavior.Cascade);

        // No navigation to PageNode or MailingList: both are nullable targets scoped by Scope, and a
        // token has to survive its target being retired so the link in an existing inbox still
        // answers rather than 500ing.

        // Each page-change email mints one or two tokens, so an automatic audit row per mint would
        // add thousands of rows per send to a table that a daily job purges once the tokens expire. The send's own Queue
        // audit entry is the record, and redeeming a token writes its own ledger rows.
        builder.ExcludeFromAutoAudit();
    }
}
