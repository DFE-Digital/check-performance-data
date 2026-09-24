using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class SendErrorTextTests
{
    [Fact]
    public void Redact_MasksEveryAddressInTheText()
    {
        var redacted = SendErrorText.Redact("Can't send to Jane.Smith@School.org or x@y.test");

        Assert.Contains(RecipientMask.Mask("jane.smith@school.org"), redacted);
        Assert.Contains(RecipientMask.Mask("x@y.test"), redacted);
        Assert.DoesNotContain("Jane.Smith@School.org", redacted);
        Assert.DoesNotContain("x@y.test", redacted);
    }

    [Fact]
    public void Redact_TruncatesAfterMasking_AndMarksTheCut()
    {
        var longText = "Failure: " + new string('a', 400) + " done@school.test";

        var redacted = SendErrorText.Redact(longText, maxLength: 50);

        Assert.NotNull(redacted);
        Assert.True(redacted!.Length <= 51);
        Assert.EndsWith("…", redacted);
    }

    [Fact]
    public void Redact_LeavesTextWithoutAddressesAlone()
    {
        Assert.Equal("A plain timeout error", SendErrorText.Redact("A plain timeout error"));
    }

    [Fact]
    public void Redact_NullOrBlank_IsNull()
    {
        Assert.Null(SendErrorText.Redact(null));
        Assert.Null(SendErrorText.Redact(""));
        Assert.Null(SendErrorText.Redact("   "));
    }
}
