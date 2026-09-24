using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Models.Notifications;
using Microsoft.AspNetCore.WebUtilities;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public class MailingListFilterQueryTests
{
    [Fact]
    public void Empty_ParsesToTheMailableDefault_WithNoErrors()
    {
        var query = new MailingListFilterQuery();

        var ok = query.TryParse(out var filter, out var errors);

        Assert.True(ok);
        Assert.Empty(errors);
        Assert.Equal(new MailingListMemberFilter(), filter);
    }

    [Fact]
    public void EveryField_ParsesIntoTheFilter()
    {
        var query = new MailingListFilterQuery
        {
            Status = "suppressed", Q = "barnet", From = "2026-01-01", To = "2026-06-30",
            OrgType = "11", La = "933", Seen = "30"
        };

        var ok = query.TryParse(out var filter, out var errors);

        Assert.True(ok);
        Assert.Empty(errors);
        Assert.Equal(new MailingListMemberFilter
        {
            Status = MailingListMemberStatus.Suppressed,
            Search = "barnet",
            JoinedFrom = new DateOnly(2026, 1, 1),
            JoinedTo = new DateOnly(2026, 6, 30),
            OrganisationTypeId = "11",
            LocalAuthority = "933",
            SeenWithinDays = 30
        }, filter);
    }

    [Theory]
    [InlineData("from", "2026-02-30")]
    [InlineData("to", "yesterday")]
    [InlineData("la", "93")]
    [InlineData("la", "9a3")]
    [InlineData("seen", "45")]
    [InlineData("status", "everyone")]
    [InlineData("orgType", "11;drop")]
    public void InvalidInput_IsAnErrorOnThatField(string field, string value)
    {
        var query = new MailingListFilterQuery();
        Set(query, field, value);

        var ok = query.TryParse(out _, out var errors);

        Assert.False(ok);
        var error = Assert.Single(errors);
        Assert.Equal(field, error.Field);
    }

    [Theory]
    [InlineData("to", "9999-12-31")]
    [InlineData("from", "0001-01-01")]
    public void OutOfRangeDate_HasARangeSpecificMessage(string field, string value)
    {
        // A syntactically real date outside the 2000-2100 window is not the same problem as
        // 30 February, and telling an admin "must be a real date" about a real date they just typed
        // says the opposite of what went wrong.
        var query = new MailingListFilterQuery();
        Set(query, field, value);

        var ok = query.TryParse(out _, out var errors);

        Assert.False(ok);
        var error = Assert.Single(errors);
        Assert.Equal(field, error.Field);
        Assert.Contains("must be between 1 January 2000 and 31 December 2100", error.Message);
    }

    [Fact]
    public void ToBeforeFrom_IsAnErrorOnTo()
    {
        var query = new MailingListFilterQuery { From = "2026-06-30", To = "2026-01-01" };

        var ok = query.TryParse(out _, out var errors);

        Assert.False(ok);
        var error = Assert.Single(errors);
        Assert.Equal("to", error.Field);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("", 1)]
    [InlineData("0", 1)]
    [InlineData("-3", 1)]
    [InlineData("abc", 1)]
    [InlineData("3", 3)]
    public void PageThatIsNotAPositiveNumber_FallsBackToOne_WithoutAnError(string? value, int expected)
    {
        var query = new MailingListFilterQuery { Page = value };

        Assert.Equal(expected, query.PageNumber);
        Assert.True(query.TryParse(out _, out var errors));
        Assert.Empty(errors);
    }

    [Fact]
    public void QLongerThan200Characters_IsAnErrorOnQ()
    {
        var query = new MailingListFilterQuery { Q = new string('a', 201) };

        var ok = query.TryParse(out _, out var errors);

        Assert.False(ok);
        var error = Assert.Single(errors);
        Assert.Equal("q", error.Field);
    }

    [Fact]
    public void ToQueryString_OmitsDefaultsAndBlankValues() =>
        Assert.Equal(string.Empty, new MailingListFilterQuery().ToQueryString());

    [Theory]
    [InlineData("all")]
    [InlineData("unconfirmed")]
    [InlineData("suppressed")]
    public void ToQueryString_RoundTripsThroughParse(string status)
    {
        var original = new MailingListFilterQuery
        {
            Status = status, Q = "barnet", From = "2026-01-01", To = "2026-06-30",
            OrgType = "11", La = "933", Seen = "30"
        };
        original.TryParse(out var originalFilter, out _);

        var reparsed = FromQueryString(original.ToQueryString());
        reparsed.TryParse(out var reparsedFilter, out var errors);

        Assert.Empty(errors);
        Assert.Equal(originalFilter, reparsedFilter);
    }

    [Fact]
    public void ToQueryString_EscapesTheSearchTerm() =>
        Assert.Equal("?q=a%26b%3Dc", new MailingListFilterQuery { Q = "a&b=c" }.ToQueryString());

    [Fact]
    public void ExportQuery_IsThePagerQueryWithoutThePage()
    {
        var query = new MailingListFilterQuery { La = "933" };

        var exportUrl = query.ToQueryString();
        var pagerUrl = query.ToQueryString(page: 3);

        Assert.Equal(exportUrl + "&page=3", pagerUrl);
    }

    private static MailingListFilterQuery FromQueryString(string queryString)
    {
        var parsed = QueryHelpers.ParseQuery(queryString);
        string? Get(string key) => parsed.TryGetValue(key, out var v) ? v.ToString() : null;

        return new MailingListFilterQuery
        {
            Status = Get("status"), Q = Get("q"), From = Get("from"), To = Get("to"),
            OrgType = Get("orgType"), La = Get("la"), Seen = Get("seen")
        };
    }

    private static void Set(MailingListFilterQuery query, string field, string value)
    {
        switch (field)
        {
            case "from": query.From = value; break;
            case "to": query.To = value; break;
            case "la": query.La = value; break;
            case "seen": query.Seen = value; break;
            case "status": query.Status = value; break;
            case "orgType": query.OrgType = value; break;
            default: throw new ArgumentOutOfRangeException(nameof(field), field, "Unknown field");
        }
    }
}
