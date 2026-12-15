using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DfE.CheckPerformanceData.Persistence.Entities;

/// <summary>
/// One ingress CSV + JSON schema pair for a checking exercise. The pupil-data exercise of a Post16
/// window has two rows (included + non-included) because LDS supplies 16-19 pupils as two files;
/// every other type has one. Both files are ingested in a single run and merged into one blob per
/// school. An exercise may hold any number of these rows, including none.
/// </summary>
public sealed class CheckingWindowDataset
{
    public Guid Id { get; init; }

    /// <summary>The exercise that consumes this file pair.</summary>
    public Guid CheckingExerciseId { get; set; }

    /// <summary>The parent exercise. Only the query filter uses it: see <see cref="CheckingWindow.DeletedAt"/>.</summary>
    public CheckingExercise? Exercise { get; init; }

    /// <summary>
    /// Legacy. Kept for one release so the release can be rolled back, and dropped by a follow-up
    /// migration once every environment has moved. No reader may use it.
    /// </summary>
    public Guid CheckingWindowId { get; set; }

    public string Name { get; init; } = string.Empty;
    public string IngressFile { get; set; } = string.Empty;
    public string IngressFileChecksum { get; set; } = string.Empty;
    public string SchemaFile { get; set; } = string.Empty;
    public string SchemaFileChecksum { get; set; } = string.Empty;

    /// <summary>Null = inclusion comes from the record's own P_INCL (KS4).</summary>
    public bool? Included { get; set; }

    /// <summary>
    /// The SOURCE tag stamped on every record from this file (#324), e.g. "16to19_LR1". Null =
    /// nothing is stamped, which is every pupil-data dataset.
    /// </summary>
    public string? SourceFile { get; set; }

    /// <summary>
    /// The exercise cannot be validated until this slot holds both files. False for a slot the
    /// supplier may not deliver at all — every results file after the main one (#324).
    /// </summary>
    public bool Required { get; set; } = true;

    /// <summary>
    /// The journey reads this slot's records. True for the supplier slots a pupil-data or results
    /// enquiry exercise is created with; false for a slot an admin adds later, which is display
    /// only. Written once, when the slot is created, and never changed by an update.
    /// </summary>
    public bool FeedsJourney { get; set; }

    /// <summary>
    /// The slot's file has been replaced by another slot's, so no run reads it. Kept, not deleted,
    /// because the releases that read it still name it and an admin can put it back in use.
    /// </summary>
    public bool Retired { get; set; }

    public int SortOrder { get; set; }
}

public sealed class CheckingWindowDatasetConfiguration : IEntityTypeConfiguration<CheckingWindowDataset>
{
    public void Configure(EntityTypeBuilder<CheckingWindowDataset> builder)
    {
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id)
            .HasDefaultValueSql("gen_random_uuid()");

        builder.Property(x => x.Name)
            .IsRequired()
            .HasMaxLength(50);

        builder.Property(x => x.SourceFile).HasMaxLength(50);
        builder.Property(x => x.Required).HasDefaultValue(true);
        builder.Property(x => x.IngressFile).HasMaxLength(255);
        builder.Property(x => x.SchemaFile).HasMaxLength(255);
        builder.Property(x => x.IngressFileChecksum).HasMaxLength(256);
        builder.Property(x => x.SchemaFileChecksum).HasMaxLength(256);

        // Names are unique within an exercise, not within a window: two exercises of the same
        // window may each hold a dataset called "pupils".
        builder.HasIndex(x => new { x.CheckingExerciseId, x.Name }).IsUnique();

        builder.HasOne(x => x.Exercise)
            .WithMany(e => e.Datasets)
            .HasForeignKey(x => x.CheckingExerciseId)
            .OnDelete(DeleteBehavior.Cascade);

        // Hides the slot when its exercise's window is deleted.
        builder.HasQueryFilter(x => x.Exercise!.Window!.DeletedAt == null);
    }
}
