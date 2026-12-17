using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Views;

// Source-file assertions on Views/QueueAdmin/Dlq.cshtml. Each test pins a condition together with
// the text it guards, so reversing a condition fails the test.
public sealed class DlqViewSourceTests
{
    private const string ViewPath = "Views/QueueAdmin/Dlq.cshtml";
    private const string NoRecipientsWarning = "No one gets an email when messages build up here";
    private const string NextDeletionSentence = "The next one is due to be deleted on";
    private const string NoAutomaticDeletionSentence = "The service does not delete these messages automatically.";

    private static string ReadViewSource()
    {
        var webDir = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "DfE.CheckPerformanceData.Web"));
        return File.ReadAllText(Path.Combine(webDir, ViewPath));
    }

    [Fact]
    public void NoRecipientsWarning_IsShownOnlyWhenThereAreNoAlertRecipients()
    {
        var source = ReadViewSource();

        var match = Regex.Match(
            source,
            @"@if \(!Model\.HasAlertRecipients\)\s*\{(?<body>[^{}]*)\}");

        Assert.True(match.Success, "the warning must sit directly inside @if (!Model.HasAlertRecipients)");
        Assert.Contains(NoRecipientsWarning, match.Groups["body"].Value);
    }

    [Fact]
    public void NextDeletionSentence_IsShownOnlyWhenThereIsANextDeletionDate_AndNamesTheDateInUtc()
    {
        var source = ReadViewSource();

        var match = Regex.Match(
            source,
            @"@if \(Model\.NextDeletionUtc is \{ \} nextDeletion\)\s*\{(?<then>[\s\S]*?)\}\s*else\s*\{(?<else>[\s\S]*?)\}");

        Assert.True(match.Success, "the sentences must sit in @if (Model.NextDeletionUtc is { } nextDeletion) / else");
        var then = match.Groups["then"].Value;
        Assert.Contains(NextDeletionSentence, then);
        Assert.Contains("nextDeletion.ToString(\"d MMMM yyyy\"", then);
        Assert.Contains("(UTC)", then);
        Assert.Contains(NoAutomaticDeletionSentence, match.Groups["else"].Value);
        Assert.DoesNotContain(NoAutomaticDeletionSentence, then);
    }

    [Fact]
    public void DeletionSentences_AreShownOnlyWhenTheQueueHoldsMessages()
    {
        var source = ReadViewSource();

        var emptyBranch = Regex.Match(
            source,
            @"@if \(Model\.Messages\.Count == 0\)\s*\{[^{}]*\}\s*else\s*\{");

        Assert.True(emptyBranch.Success, "the empty-queue test must be @if (Model.Messages.Count == 0) { ... } else {");
        var afterElse = emptyBranch.Index + emptyBranch.Length;
        foreach (var sentence in new[] { NextDeletionSentence, NoAutomaticDeletionSentence })
        {
            var at = source.IndexOf(sentence, StringComparison.Ordinal);
            Assert.True(at >= afterElse,
                $"'{sentence}' appears at {at}, before the else branch at {afterElse}, so an empty queue would show it");
        }
    }

    [Fact]
    public void RetentionPeriod_SaysOneDayForOne_AndTheNumberOfDaysOtherwise()
    {
        var source = ReadViewSource();

        Assert.Matches(
            @"Model\.RetentionDays == 1\s*\?\s*""1 day""\s*:\s*\$""\{Model\.RetentionDays\} days""",
            source);
    }
}
