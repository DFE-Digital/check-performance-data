using System.Text.Json;
using CsvHelper;

namespace DfE.CheckPerformanceData.Infrastructure.Ingress;

/// <summary>The input CSV breaks a structural rule. <see cref="Code"/> is an <see cref="IngressFailureCode"/>.</summary>
internal sealed class MalformedIngressCsvException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// The result of splitting one CSV into bucket blobs. A bucket holds every row of the schools that
/// hash to it, in file order, so one bucket is small enough to hold in memory.
/// </summary>
/// <param name="Headers">The header names, with the byte order mark removed.</param>
/// <param name="InstitutionColumn">The header that holds the school key, or null when the file has none.</param>
/// <param name="BucketNames">One blob name in the workspace for each bucket. The entry is null when no row hashes to the bucket.</param>
/// <param name="SchoolRowCounts">The row count of each school, in the order the schools first appear in the file.</param>
/// <param name="RowCount">The number of rows that went to a bucket.</param>
/// <param name="SkippedRows">The number of rows that the caller asked to leave out.</param>
internal sealed record CsvPartition(
    string[] Headers,
    string? InstitutionColumn,
    IReadOnlyList<string?> BucketNames,
    IReadOnlyDictionary<string, int> SchoolRowCounts,
    int RowCount,
    int SkippedRows);

/// <summary>
/// Reads a CSV once, with the same checks as the whole-file reader, and appends each row to a bucket
/// file chosen by a hash of its school key. Memory holds one row and the map of school row counts.
/// </summary>
internal static class CsvSchoolPartitioner
{
    public const int DefaultBucketCount = 256;
    public const string UnknownSchool = "UnknownSchool";

    public static CsvPartition Partition(
        CsvReader csv,
        IngressWorkspace workspace,
        string institutionKey,
        string urnKey,
        IngressSummaryCapture? summaryCapture,
        int slotIndex,
        int bucketCount = DefaultBucketCount,
        Func<string, bool>? skipSchool = null)
    {
        if (!csv.Read())
            throw new MalformedIngressCsvException(IngressFailureCode.MalformedHeader, "Ingress CSV has no header row.");

        csv.ReadHeader();
        string[]? headers = csv.HeaderRecord;
        if (headers is null || headers.Length == 0)
            throw new MalformedIngressCsvException(IngressFailureCode.MalformedHeader, "Ingress CSV has no header row.");

        string[] normalizedHeaders = headers.ToArray();
        normalizedHeaders[0] = normalizedHeaders[0].TrimStart('\uFEFF');
        if (normalizedHeaders.Any(string.IsNullOrWhiteSpace) ||
            normalizedHeaders.Distinct(StringComparer.OrdinalIgnoreCase).Count() != normalizedHeaders.Length)
            throw new MalformedIngressCsvException(IngressFailureCode.MalformedHeader, "Ingress CSV has a blank or duplicate header.");

        string? institutionColumn = CsvSchemaFileProcessor.FindHeader(normalizedHeaders, institutionKey);
        string? urnColumn = CsvSchemaFileProcessor.FindHeader(normalizedHeaders, urnKey);
        int institutionIndex = institutionColumn is null ? -1 : Array.IndexOf(normalizedHeaders, institutionColumn);
        int urnIndex = urnColumn is null ? -1 : Array.IndexOf(normalizedHeaders, urnColumn);
        summaryCapture?.SetUrnColumn(slotIndex, urnColumn is not null);

        string?[] bucketNames = new string?[bucketCount];
        StreamWriter?[] writers = new StreamWriter?[bucketCount];
        Dictionary<string, int> schoolRowCounts = new(StringComparer.Ordinal);
        int rowCount = 0;
        int skippedRows = 0;

        try
        {
            while (csv.Read())
            {
                if (csv.Parser.Count != normalizedHeaders.Length)
                    throw new MalformedIngressCsvException(IngressFailureCode.MalformedRow, "Ingress CSV has a row with the wrong number of columns.");

                string[] values = new string[csv.Parser.Count];
                bool blank = true;
                for (int index = 0; index < values.Length; index++)
                {
                    string? field = csv.GetField(index);
                    values[index] = field ?? string.Empty;
                    blank &= string.IsNullOrWhiteSpace(field);
                }

                if (blank)
                    throw new MalformedIngressCsvException(IngressFailureCode.MalformedRow, "Ingress CSV contains a blank row.");

                string school = institutionIndex < 0 ? UnknownSchool : values[institutionIndex];
                summaryCapture?.AddRow(slotIndex, Identifier(values, institutionIndex), Identifier(values, urnIndex));

                // A skipped school keeps its summary row. Its rows go no further.
                if (institutionIndex >= 0 && skipSchool?.Invoke(school) == true)
                {
                    skippedRows++;
                    continue;
                }

                int bucket = BucketFor(school, bucketCount);
                StreamWriter writer = writers[bucket] ??= OpenBucket(workspace, bucketNames, bucket);

                // One JSON array on one line. JSON escapes line breaks, so a quoted field that
                // contains line breaks stays on its line.
                writer.WriteLine(JsonSerializer.Serialize(values));

                schoolRowCounts[school] = schoolRowCounts.GetValueOrDefault(school) + 1;
                rowCount++;
            }
        }
        finally
        {
            foreach (StreamWriter? writer in writers)
            {
                writer?.Dispose();
            }
        }

        return new CsvPartition(normalizedHeaders, institutionColumn, bucketNames, schoolRowCounts, rowCount, skippedRows);
    }

    /// <summary>
    /// Reads one bucket and groups its rows by school. Rows keep their file order within a school.
    /// A record has the same shape as a record from the whole-file reader.
    /// </summary>
    public static List<KeyValuePair<string, List<IDictionary<string, object>>>> ReadBucket(
        IngressWorkspace workspace, CsvPartition partition, int bucket)
    {
        List<KeyValuePair<string, List<IDictionary<string, object>>>> schools = [];
        string? name = partition.BucketNames[bucket];
        if (name is null)
        {
            return schools;
        }

        Dictionary<string, List<IDictionary<string, object>>> bySchool = new(StringComparer.Ordinal);
        int institutionIndex = partition.InstitutionColumn is null
            ? -1
            : Array.IndexOf(partition.Headers, partition.InstitutionColumn);

        using Stream blob = workspace.OpenRead(name);
        using StreamReader reader = new(blob);
        while (reader.ReadLine() is { } line)
        {
            string[] values = JsonSerializer.Deserialize<string[]>(line)!;
            Dictionary<string, object> record = new(StringComparer.Ordinal);
            for (int column = 0; column < partition.Headers.Length; column++)
            {
                record.Add(partition.Headers[column], values[column]);
            }

            string school = institutionIndex < 0 ? UnknownSchool : values[institutionIndex];
            if (!bySchool.TryGetValue(school, out List<IDictionary<string, object>>? rows))
            {
                rows = [];
                bySchool[school] = rows;
                schools.Add(new KeyValuePair<string, List<IDictionary<string, object>>>(school, rows));
            }

            rows.Add(record);
        }

        return schools;
    }

    // FNV-1a. string.GetHashCode differs between processes, and the bucket of a school should not.
    internal static int BucketFor(string school, int bucketCount)
    {
        uint hash = 2166136261;
        foreach (char c in school)
        {
            hash = (hash ^ c) * 16777619;
        }

        return (int)(hash % (uint)bucketCount);
    }

    private static StreamWriter OpenBucket(IngressWorkspace workspace, string?[] bucketNames, int bucket)
    {
        IngressWorkspace.TempBlobWriter blob = workspace.CreateWriter();
        bucketNames[bucket] = blob.Name;
        return new StreamWriter(blob);
    }

    private static string? Identifier(string[] values, int index)
    {
        if (index < 0)
            return null;

        string identifier = values[index];
        return string.IsNullOrWhiteSpace(identifier) ? null : identifier.Trim();
    }
}
