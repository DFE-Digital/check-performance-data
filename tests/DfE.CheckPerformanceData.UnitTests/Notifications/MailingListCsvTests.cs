using System.Globalization;
using CsvHelper;
using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public class MailingListCsvTests
{
    private static MailingListMember Member(
        string email = "person@school.test",
        string? displayName = "Person",
        string? organisationName = "School",
        string? urn = "100000",
        string? laestab = "9334070",
        string? typeId = "11",
        string? ukprn = "10001234",
        DateTime? joinedAtUtc = null,
        DateTime? lastSeenAtUtc = null,
        bool confirmed = true,
        bool suppressed = false) => new()
        {
            Email = email,
            DisplayName = displayName,
            OrganisationName = organisationName,
            OrganisationUrn = urn,
            Laestab = laestab,
            OrganisationTypeId = typeId,
            Ukprn = ukprn,
            JoinedAtUtc = joinedAtUtc ?? new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc),
            LastSeenAtUtc = lastSeenAtUtc,
            Confirmed = confirmed,
            Suppressed = suppressed
        };

    private static async IAsyncEnumerable<MailingListMember> AsyncOf(params MailingListMember[] members)
    {
        foreach (var member in members)
        {
            yield return member;
        }

        await Task.CompletedTask;
    }

    [Fact]
    public void Header_EndsWithSourcePageAfterSuppressed() =>
        Assert.Equal(
            new[]
            {
                "Email", "First name", "Last name", "Sign-in name", "Organisation", "URN", "LAESTAB",
                "Organisation type", "UKPRN", "Joined", "Last signed in", "Confirmed", "Suppressed", "Source page"
            },
            MailingListCsv.Header);

    [Fact]
    public async Task NamesGoThroughTheFormulaGuard()
    {
        var writer = new StringWriter();

        await MailingListCsv.WriteAsync(
            writer, AsyncOf(Member() with { FirstName = "=cmd" }), CancellationToken.None);

        var output = writer.ToString();
        Assert.Contains("'=cmd", output);
    }

    [Fact]
    public void Fields_FormatsDatesAsIsoAndFlagsAsYesNo()
    {
        var member = Member(
            joinedAtUtc: new DateTime(2026, 3, 4, 0, 0, 0, DateTimeKind.Utc),
            lastSeenAtUtc: new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc),
            confirmed: true, suppressed: true);

        var fields = MailingListCsv.Fields(member);

        Assert.Equal("2026-03-04", fields[9]);
        Assert.Equal("2026-06-01", fields[10]);
        Assert.Equal("Yes", fields[11]);
        Assert.Equal("Yes", fields[12]);
    }

    [Fact]
    public void Row_SourcePage_IsThePath() =>
        Assert.Equal("/help/sign-up", MailingListCsv.Fields(Member() with { SourcePagePath = "/help/sign-up" })[13]);

    [Fact]
    public void Row_SourcePage_IsBlankWhenUnknown() =>
        Assert.Null(MailingListCsv.Fields(Member() with { SourcePagePath = null })[13]);

    [Fact]
    public async Task Row_SourcePage_IsNeutralised()
    {
        var writer = new StringWriter();

        await MailingListCsv.WriteAsync(
            writer, AsyncOf(Member() with { SourcePagePath = "=cmd" }), CancellationToken.None);

        Assert.Contains("'=cmd", writer.ToString());
    }

    [Fact]
    public void Fields_LeaveLastSignedInBlankWhenNeverSeen()
    {
        var fields = MailingListCsv.Fields(Member(lastSeenAtUtc: null));

        Assert.Null(fields[10]);
    }

    [Fact]
    public async Task WriteAsync_EscapesEveryFieldThroughCsvField()
    {
        var writer = new StringWriter();

        await MailingListCsv.WriteAsync(
            writer, AsyncOf(Member(displayName: "=SUM(A1)")), CancellationToken.None);

        var output = writer.ToString();
        Assert.Contains("'=SUM(A1)", output);
        Assert.DoesNotContain(",=SUM", output);
    }

    [Fact]
    public async Task WriteAsync_RoundTripsACommaAQuoteAndANewline()
    {
        const string original = "St Mary's, \"The\" School\nAnnexe";
        var writer = new StringWriter();

        await MailingListCsv.WriteAsync(
            writer, AsyncOf(Member(organisationName: original)), CancellationToken.None);

        using var reader = new StringReader(writer.ToString());
        using var csv = new CsvReader(reader, CultureInfo.InvariantCulture);
        await csv.ReadAsync();
        csv.ReadHeader();
        await csv.ReadAsync();

        Assert.Equal(original, csv.GetField(4));
    }

    [Fact]
    public async Task WriteAsync_TerminatesRowsWithCrLf()
    {
        var writer = new StringWriter();

        await MailingListCsv.WriteAsync(writer, AsyncOf(Member(), Member()), CancellationToken.None);

        var output = writer.ToString();
        Assert.Equal(3, output.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.DoesNotContain("\r\n\n", output);
    }
}
