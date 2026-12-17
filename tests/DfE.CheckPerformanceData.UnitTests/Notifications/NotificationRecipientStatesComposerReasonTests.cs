using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Models.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// The email composers write skip reasons too, through ComposedEmail.Skip("..."). Each one needs
// plain English on the send history, in words that fit the kind of send.
public sealed class NotificationRecipientStatesComposerReasonTests
{
    private static string ThisFilePath([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    private static string SrcDir() => Path.GetFullPath(Path.Combine(
        Path.GetDirectoryName(ThisFilePath())!, "..", "..", "..", "src"));

    [Fact]
    public void EverySkipReasonAComposerWrites_HasPlainEnglishText()
    {
        var pattern = new Regex(@"ComposedEmail\.Skip\(""([A-Za-z]+)""\)");
        var reasons = Directory.EnumerateFiles(SrcDir(), "*.cs", SearchOption.AllDirectories)
            .SelectMany(file => pattern.Matches(File.ReadAllText(file)).Select(m => m.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("NothingToSend", reasons);
        foreach (var reason in reasons)
        {
            Assert.NotEqual(reason, NotificationSendDisplay.SkipReasonText(reason));
        }
    }

    [Fact]
    public void AWelcomeSkippedBecauseThePersonLeft_SaysTheyLeftTheList()
    {
        Assert.Equal("The person left the mailing list before this was sent",
            NotificationSendDisplay.SkipReasonText("Unsubscribed", NotificationSendKinds.ListWelcome));
    }

    [Theory]
    [InlineData(NotificationSendKinds.PageChanged)]
    [InlineData(null)]
    public void APageEmailSkippedBecauseThePersonLeft_SaysTheyStoppedFollowing(string? kind)
    {
        Assert.Equal("The person stopped following the page before this was sent",
            NotificationSendDisplay.SkipReasonText("Unsubscribed", kind));
    }

    [Fact]
    public void ASummaryWithNothingInIt_SaysSo()
    {
        Assert.Equal("Nothing was waiting for this summary email",
            NotificationSendDisplay.SkipReasonText("NothingToSend", NotificationSendKinds.DailyDigest));
    }
}
