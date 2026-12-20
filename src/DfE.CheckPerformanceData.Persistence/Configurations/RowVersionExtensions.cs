using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DfE.CheckPerformanceData.Persistence.Configurations;

internal static class RowVersionExtensions
{
    // The row version is the Postgres system column xmin, mapped as a shadow property and used as
    // the concurrency token. No column is added: every table has xmin already.
    public static EntityTypeBuilder<T> HasXminRowVersion<T>(this EntityTypeBuilder<T> builder) where T : class
    {
        builder.Property<uint>("xmin")
            .HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
        return builder;
    }
}
