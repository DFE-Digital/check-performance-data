using DfE.CheckPerformanceData.Application.Notifications;
using Xunit;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class EmailTemplateTextTests
{
    private static EmailTemplateVersionDto Published(string subject, string body) => new()
    {
        Id = Guid.NewGuid(), VersionId = 1, IsLive = true, Subject = subject, Body = body,
        MinorVersion = 0, CreatedAtUtc = DateTime.UtcNow
    };

    [Fact]
    public void IsUnchanged_IsFalse_WhenNothingIsPublished() =>
        Assert.False(EmailTemplateText.IsUnchanged(null, "S", "B"));

    [Fact]
    public void IsUnchanged_IsTrue_ForTheSameWords() =>
        Assert.True(EmailTemplateText.IsUnchanged(Published("S", "line1\nline2"), "S", "line1\nline2"));

    [Fact]
    public void IsUnchanged_IgnoresLineEndingDifferences() =>
        Assert.True(EmailTemplateText.IsUnchanged(Published("S", "line1\nline2"), "S", "line1\r\nline2"));

    [Theory]
    [InlineData("S2", "B")]
    [InlineData("S", "B2")]
    public void IsUnchanged_IsFalse_WhenTheSubjectOrBodyDiffers(string subject, string body) =>
        Assert.False(EmailTemplateText.IsUnchanged(Published("S", "B"), subject, body));

    [Fact]
    public void IsUnchanged_TreatsNullPostedTextAsEmpty() =>
        Assert.True(EmailTemplateText.IsUnchanged(Published("", ""), null, null));
}
