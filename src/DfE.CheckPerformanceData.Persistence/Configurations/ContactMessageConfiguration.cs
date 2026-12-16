using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DfE.CheckPerformanceData.Persistence.Configurations;

internal sealed class ContactMessageConfiguration : IEntityTypeConfiguration<ContactMessage>
{
    public void Configure(EntityTypeBuilder<ContactMessage> builder)
    {
        builder.ToTable("contact_messages");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();

        builder.Property(x => x.SubmittedAtUtc)
            .HasColumnName("submitted_at_utc")
            .HasColumnType("timestamp with time zone");

        builder.Property(x => x.QueryType).HasColumnName("query_type").HasMaxLength(100);
        builder.Property(x => x.RequesterName).HasColumnName("requester_name").IsRequired().HasMaxLength(200);
        builder.Property(x => x.RequesterEmail).HasColumnName("requester_email").IsRequired().HasMaxLength(254);
        builder.Property(x => x.Subject).HasColumnName("subject").IsRequired().HasMaxLength(200);
        builder.Property(x => x.WasSignedIn).HasColumnName("was_signed_in");
        builder.Property(x => x.Status).HasColumnName("status").IsRequired().HasMaxLength(20);
        builder.Property(x => x.ZendeskTicketId).HasColumnName("zendesk_ticket_id");

        builder.Property(x => x.SentAtUtc)
            .HasColumnName("sent_at_utc")
            .HasColumnType("timestamp with time zone");

        builder.Property(x => x.QuestionsJson).HasColumnName("questions").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.AttachmentsJson).HasColumnName("attachments").HasColumnType("jsonb").IsRequired();

        builder.HasIndex(x => x.SubmittedAtUtc).HasDatabaseName("ix_contact_messages_submitted_at");
    }
}
