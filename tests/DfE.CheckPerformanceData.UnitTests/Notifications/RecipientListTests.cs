using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// Shared by the admin test-email form and (from the multi-address template-test-send upgrade)
// the template test-send form: a comma/semicolon-separated list of addresses, validated
// all-or-nothing so a form never sends to some addresses silently and rejects others.
public sealed class RecipientListTests
{
    [Fact]
    public void Parse_SplitsOnCommasAndSemicolons_TrimsAndLowerCases()
    {
        var result = RecipientList.Parse(" Jane@Example.com, bob@example.com;carol@example.com ", max: 10);

        Assert.Equal(["jane@example.com", "bob@example.com", "carol@example.com"], result.Addresses);
        Assert.Empty(result.Invalid);
        Assert.False(result.IsEmpty);
        Assert.False(result.TooMany);
    }

    [Fact]
    public void Parse_DropsEmptyEntries_FromRepeatedSeparators()
    {
        var result = RecipientList.Parse("jane@example.com,,;  ;bob@example.com", max: 10);

        Assert.Equal(["jane@example.com", "bob@example.com"], result.Addresses);
    }

    [Fact]
    public void Parse_DeduplicatesOnTheNormalisedForm()
    {
        var result = RecipientList.Parse("Jane@Example.com, jane@example.com", max: 10);

        Assert.Equal(["jane@example.com"], result.Addresses);
    }

    [Fact]
    public void Parse_NullOrWhitespace_IsEmpty()
    {
        Assert.True(RecipientList.Parse(null, max: 10).IsEmpty);
        Assert.True(RecipientList.Parse("   ", max: 10).IsEmpty);
        Assert.True(RecipientList.Parse("", max: 10).IsEmpty);
    }

    [Fact]
    public void Parse_MalformedAddress_IsReportedAsInvalid_AndNotInAddresses()
    {
        var result = RecipientList.Parse("jane@example.com, not-an-address", max: 10);

        Assert.Equal(["jane@example.com"], result.Addresses);
        Assert.Equal(["not-an-address"], result.Invalid);
        Assert.False(result.IsEmpty);
    }

    [Fact]
    public void Parse_MoreThanMax_SetsTooMany_ButStillReturnsEveryAddress()
    {
        var raw = string.Join(",", Enumerable.Range(1, 11).Select(i => $"a{i}@example.com"));

        var result = RecipientList.Parse(raw, max: 10);

        Assert.True(result.TooMany);
        Assert.Equal(11, result.Addresses.Count);
    }

    [Fact]
    public void Parse_ExactlyMax_IsNotTooMany()
    {
        var raw = string.Join(",", Enumerable.Range(1, 10).Select(i => $"a{i}@example.com"));

        var result = RecipientList.Parse(raw, max: 10);

        Assert.False(result.TooMany);
        Assert.Equal(10, result.Addresses.Count);
    }
}
