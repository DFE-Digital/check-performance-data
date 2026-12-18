using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DfE.CheckPerformanceData.Persistence.Configurations;

internal sealed class SubscriberConfiguration : IEntityTypeConfiguration<Subscriber>
{
    public void Configure(EntityTypeBuilder<Subscriber> builder)
    {
        builder.ToTable("subscribers");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();

        // Marked IsPersonalData(), not excluded outright: the row is still worth auditing (who
        // created or changed a subscriber, and when), but the automatic audit must never hold the
        // value of any of them. That includes the organisation snapshot below: a school or trust
        // stored against a row id can identify one person in a small setting, and the audit table
        // cannot have rows removed. See AutoAuditAnnotations and PortalDbContext.CollectAuditEntries.
        builder.Property(x => x.UserSub).HasColumnName("user_sub").HasMaxLength(200).IsPersonalData();
        builder.Property(x => x.EmailNormalised)
            .HasColumnName("email_normalised").IsRequired().HasMaxLength(320).IsPersonalData();
        builder.Property(x => x.DisplayName).HasColumnName("display_name").HasMaxLength(SubscriberDisplayName.MaxLength).IsPersonalData();
        builder.Property(x => x.Origin).HasColumnName("origin").IsRequired().HasMaxLength(20);
        builder.Property(x => x.ConfirmedAtUtc)
            .HasColumnName("confirmed_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.DigestCadence)
            .HasColumnName("digest_cadence").IsRequired().HasMaxLength(20).HasDefaultValue(DigestCadence.Immediate);
        builder.Property(x => x.SuppressedAtUtc)
            .HasColumnName("suppressed_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.SuppressionReason)
            .HasColumnName("suppression_reason").HasMaxLength(100);
        builder.Property(x => x.SuppressionClearedAtUtc)
            .HasColumnName("suppression_cleared_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.OrganisationName)
            .HasColumnName("organisation_name").HasMaxLength(200).IsPersonalData();
        builder.Property(x => x.Ukprn).HasColumnName("ukprn").HasMaxLength(20).IsPersonalData();
        builder.Property(x => x.OrganisationUrn).HasColumnName("organisation_urn").HasMaxLength(20).IsPersonalData();
        builder.Property(x => x.OrganisationLaestab).HasColumnName("organisation_laestab").HasMaxLength(20).IsPersonalData();
        builder.Property(x => x.OrganisationTypeId).HasColumnName("organisation_type_id").HasMaxLength(20);
        builder.Property(x => x.CreatedAtUtc)
            .HasColumnName("created_at_utc").HasColumnType("timestamp with time zone");
        builder.Property(x => x.LastSeenAtUtc)
            .HasColumnName("last_seen_at_utc").HasColumnType("timestamp with time zone");

        // Two partial unique indexes rather than one over both columns, because the two identity
        // spaces have different rules.
        //
        // One signed-in person is one row: unique on the DfE Sign-in subject.
        builder.HasIndex(x => x.UserSub)
            .HasDatabaseName("ux_subscribers_user_sub")
            .IsUnique()
            .HasFilter("user_sub IS NOT NULL");

        // One anonymous address is one row. Scoped to rows with no UserSub deliberately: a global
        // unique index on the address would make a second DfE Sign-in account sharing an address
        // fail to sign in, turning somebody else's identity-provider quirk into an outage here.
        builder.HasIndex(x => x.EmailNormalised, "ux_subscribers_email_anonymous")
            .IsUnique()
            .HasFilter("user_sub IS NULL");

        // Not unique: used to find every row for an address during an identity merge, and to
        // de-duplicate an audience at send time. Both indexes on this column pass a name to
        // HasIndex. Without a name, EF treats the two calls as one index.
        builder.HasIndex(x => x.EmailNormalised, "ix_subscribers_email_normalised");

        // The send path's first question is "may this address be emailed at all?".
        builder.HasIndex(x => x.SuppressedAtUtc).HasDatabaseName("ix_subscribers_suppressed_at_utc");
    }
}
