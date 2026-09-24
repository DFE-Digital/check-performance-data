using DfE.CheckPerformanceData.Infrastructure.Notify;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notify;

// GOV.UK Notify's raw preview response, read directly with System.Text.Json rather than through
// the SDK's own response model — the installed SDK version does not expose the response's "html"
// field on that model, even though the API returns it.
public sealed class NotifyPreviewJsonTests
{
    [Fact]
    public void Parse_WithHtml_ReadsAllThreeFields()
    {
        const string json = """
            {"id":"11111111-1111-1111-1111-111111111111","type":"email","version":3,
             "body":"Plain text body","subject":"A subject",
             "html":"<p>Plain text body</p>"}
            """;

        var result = NotifyPreviewJson.Parse(json);

        Assert.Equal("A subject", result.Subject);
        Assert.Equal("Plain text body", result.Body);
        Assert.Equal("<p>Plain text body</p>", result.Html);
    }

    [Fact]
    public void Parse_WithNoHtmlField_LeavesHtmlNull()
    {
        const string json = """{"body":"Plain text body","subject":"A subject"}""";

        var result = NotifyPreviewJson.Parse(json);

        Assert.Equal("A subject", result.Subject);
        Assert.Equal("Plain text body", result.Body);
        Assert.Null(result.Html);
    }

    [Fact]
    public void Parse_WithHtmlExplicitlyNull_LeavesHtmlNull()
    {
        const string json = """{"body":"B","subject":"S","html":null}""";

        var result = NotifyPreviewJson.Parse(json);

        Assert.Null(result.Html);
    }
}
