using System.Globalization;
using CsvHelper;
using DfE.CheckPerformanceData.Infrastructure.Ingress;

namespace DfE.CheckPerformanceData.UnitTests.Ingress;

public sealed class CsvSchoolPartitionerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cpd-partitioner-tests-" + Guid.NewGuid().ToString("N"));
    private readonly IngressWorkspace _workspace;

    public CsvSchoolPartitionerTests()
    {
        _workspace = new IngressWorkspace(_root);
    }

    public void Dispose()
    {
        _workspace.Dispose();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private CsvPartition Partition(string csvText, int bucketCount = CsvSchoolPartitioner.DefaultBucketCount)
    {
        using StringReader reader = new(csvText);
        using CsvReader csv = new(reader, CultureInfo.InvariantCulture);
        return CsvSchoolPartitioner.Partition(csv, _workspace, "LAESTAB", "URN", null, 0, bucketCount);
    }

    private static Dictionary<string, List<string>> ReadAll(CsvPartition partition, string valueColumn)
    {
        Dictionary<string, List<string>> result = new();
        for (int bucket = 0; bucket < partition.BucketPaths.Count; bucket++)
        {
            foreach (KeyValuePair<string, List<IDictionary<string, object>>> school in CsvSchoolPartitioner.ReadBucket(partition, bucket))
            {
                result[school.Key] = school.Value.Select(r => (string)r[valueColumn]).ToList();
            }
        }

        return result;
    }

    [Fact]
    public void Unsorted_rows_group_by_school_and_keep_file_order()
    {
        CsvPartition partition = Partition("LAESTAB,Name\n100,a\n200,b\n100,c\n300,d\n200,e\n100,f\n");

        Dictionary<string, List<string>> rows = ReadAll(partition, "Name");

        Assert.Equal(["a", "c", "f"], rows["100"]);
        Assert.Equal(["b", "e"], rows["200"]);
        Assert.Equal(["d"], rows["300"]);
        Assert.Equal(6, partition.RowCount);
        Assert.Equal(["100", "200", "300"], partition.SchoolRowCounts.Keys);
        Assert.Equal(3, partition.SchoolRowCounts["100"]);
    }

    [Fact]
    public void A_school_split_across_the_file_lands_in_one_bucket()
    {
        CsvPartition partition = Partition("LAESTAB,Name\n100,a\n200,b\n100,c\n");

        int bucketsHolding100 = Enumerable.Range(0, partition.BucketPaths.Count)
            .Count(b => CsvSchoolPartitioner.ReadBucket(partition, b).Any(s => s.Key == "100"));

        Assert.Equal(1, bucketsHolding100);
    }

    [Fact]
    public void Many_schools_share_few_buckets_without_mixing_their_rows()
    {
        CsvPartition partition = Partition(
            "LAESTAB,Name\n" + string.Join("\n", Enumerable.Range(0, 50).Select(i => $"{i % 10},row{i}")) + "\n",
            bucketCount: 2);

        Dictionary<string, List<string>> rows = ReadAll(partition, "Name");

        Assert.Equal(10, rows.Count);
        Assert.All(rows, pair => Assert.Equal(5, pair.Value.Count));
        Assert.Equal(2, partition.BucketPaths.Count);
    }

    [Fact]
    public void A_blank_school_key_is_its_own_school()
    {
        CsvPartition partition = Partition("LAESTAB,Name\n,a\n100,b\n,c\n");

        Dictionary<string, List<string>> rows = ReadAll(partition, "Name");

        Assert.Equal(["a", "c"], rows[""]);
        Assert.Equal(["b"], rows["100"]);
    }

    [Fact]
    public void A_file_without_the_school_column_groups_under_unknown_school()
    {
        CsvPartition partition = Partition("Name\na\nb\n");

        Assert.Null(partition.InstitutionColumn);
        Assert.Equal(["a", "b"], ReadAll(partition, "Name")[CsvSchoolPartitioner.UnknownSchool]);
    }

    [Fact]
    public void The_school_column_is_found_whatever_its_case_and_a_byte_order_mark_is_removed()
    {
        CsvPartition partition = Partition("\uFEFFlaestab,Name\n100,a\n");

        Assert.Equal("laestab", partition.InstitutionColumn);
        Assert.Equal("laestab", partition.Headers[0]);
        Assert.Equal(["a"], ReadAll(partition, "Name")["100"]);
    }

    [Fact]
    public void A_row_with_the_wrong_column_count_is_malformed()
    {
        MalformedIngressCsvException ex = Assert.Throws<MalformedIngressCsvException>(
            () => Partition("LAESTAB,Name\n100,a,extra\n"));

        Assert.Equal(IngressFailureCode.MalformedRow, ex.Code);
        Assert.Equal("Ingress CSV has a row with the wrong number of columns.", ex.Message);
    }

    [Fact]
    public void A_blank_row_is_malformed()
    {
        MalformedIngressCsvException ex = Assert.Throws<MalformedIngressCsvException>(
            () => Partition("LAESTAB,Name\n100,a\n , \n"));

        Assert.Equal(IngressFailureCode.MalformedRow, ex.Code);
        Assert.Equal("Ingress CSV contains a blank row.", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("LAESTAB,,Name\n1,2,3\n")]
    [InlineData("LAESTAB,laestab\n1,2\n")]
    public void A_missing_blank_or_duplicate_header_is_malformed(string csvText)
    {
        MalformedIngressCsvException ex = Assert.Throws<MalformedIngressCsvException>(() => Partition(csvText));

        Assert.Equal(IngressFailureCode.MalformedHeader, ex.Code);
    }

    [Fact]
    public void A_quoted_field_with_line_breaks_stays_one_row()
    {
        CsvPartition partition = Partition("LAESTAB,Name\n100,\"line one\r\nline two\"\n100,b\n");

        List<string> names = ReadAll(partition, "Name")["100"];

        Assert.Equal(2, partition.RowCount);
        Assert.Equal(["line one\r\nline two", "b"], names);
    }

    [Fact]
    public void A_header_only_file_has_no_rows_and_no_buckets()
    {
        CsvPartition partition = Partition("LAESTAB,Name\n");

        Assert.Equal(0, partition.RowCount);
        Assert.All(partition.BucketPaths, Assert.Null);
    }

    [Fact]
    public void The_bucket_of_a_school_is_the_same_every_time()
    {
        Assert.Equal(CsvSchoolPartitioner.BucketFor("1234567", 256), CsvSchoolPartitioner.BucketFor("1234567", 256));
        Assert.InRange(CsvSchoolPartitioner.BucketFor("1234567", 256), 0, 255);
    }
}
