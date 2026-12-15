using DfE.CheckPerformanceData.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DfE.CheckPerformanceData.Persistence.Entities;

public sealed class CheckingWindow
{
    public Guid Id { get; init; }
    public DateTime StartDate { get; init; }
    public DateTime EndDate { get; init; }
    public KeyStages KeyStage { get; init; }
    public CheckingWindowType CheckingWindowType { get; init; }
    public string Title { get; init; } = string.Empty;
    public string TurnaroundCommitment { get; init; } = string.Empty;

    /// <summary>
    /// AB#298317: when the school will next be able to review its data — shown to schools as month
    /// and year once the pupil-data exercise has closed. Null until an admin sets it; the day is
    /// captured by the date input but never shown.
    /// </summary>
    public DateTime? NextOpportunity { get; init; }

    public bool Published { get; init; } = false;
    public string IngressFile { get; init; } = string.Empty;
    public string SchemaFile { get; init; } = string.Empty;
    public string IngressFileChecksum { get; init; } = string.Empty;
    public string SchemaFileChecksum { get; init; } = string.Empty;

    // #319: the validation stamp moved down to CheckingExercise. A window is no longer validated as
    // a whole — each exercise validates its own ingress + schema pair, on its own dates, and a
    // window is usable while another exercise is still unvalidated. Anything asking "is this window
    // validated" must now say which exercise it means, or fold the answer across all of them.

    /// <summary>
    /// The window's checking exercises, in sort order, and the only route to its ingress files —
    /// a dataset belongs to the exercise that consumes it. A configured window is meant to have at
    /// least one, and the window's own StartDate/EndDate equals the union of these rows — the admin
    /// wizard derives the outer pair rather than asking for it (#319), so the two cannot disagree.
    /// </summary>
    public List<CheckingExercise> CheckingExercises { get; init; } = [];

    /// <summary>
    /// UTC instant at which an admin deleted the window. Null for a window that is not deleted.
    /// A deleted window keeps all its rows and blobs. The query filter below hides the window, and
    /// the filter on each child table hides its rows. An admin can restore it from Deleted windows.
    /// </summary>
    public DateTime? DeletedAt { get; set; }

    /// <summary>
    /// The email address of the admin who deleted the window, or their DfE Sign-in user id when
    /// the sign-in gave no email address. Null when not deleted.
    /// </summary>
    public string? DeletedBy { get; set; }
}

public sealed class CheckingWindowConfiguration : IEntityTypeConfiguration<CheckingWindow>
{
    public void Configure(EntityTypeBuilder<CheckingWindow> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id)
            .HasDefaultValueSql("gen_random_uuid()");

        builder.Property(x => x.StartDate)
            .IsRequired()
            .HasColumnType("timestamp without time zone");

        builder.Property(x => x.EndDate)
            .IsRequired()
            .HasColumnType("timestamp without time zone");

        builder.Property(x => x.KeyStage)
            .IsRequired()
            .HasConversion<string>();

        builder.Property(x => x.CheckingWindowType)
            .IsRequired()
            .HasConversion<string>();

        builder.Property(x => x.Title)
            .IsRequired()
            .HasMaxLength(200);

        builder.Property(x => x.TurnaroundCommitment)
            .HasMaxLength(200);

        builder.Property(x => x.NextOpportunity)
            .HasColumnType("timestamp without time zone");

        builder.Property(x => x.IngressFile)
            .HasMaxLength(255);
        
        builder.Property(x => x.SchemaFile)
            .HasMaxLength(255);
        
        builder.Property(x => x.IngressFileChecksum)
            .HasMaxLength(256);
        
        builder.Property(x => x.SchemaFileChecksum)
            .HasMaxLength(256);

        builder.Property(x => x.DeletedAt)
            .HasColumnType("timestamp with time zone");

        builder.Property(x => x.DeletedBy)
            .HasMaxLength(256);

        // A deleted window is hidden from every query. Each child table has a filter through its
        // parent, so its rows are hidden too. Only DeletedWindowRepository reads past this filter.
        builder.HasQueryFilter(w => w.DeletedAt == null);
    }
}