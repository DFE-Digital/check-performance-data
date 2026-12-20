using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Models.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class NotificationRecipientStatesTests
{
    [Theory]
    [InlineData("Pending", "Waiting")]
    [InlineData("Sending", "Sending")]
    [InlineData("Sent", "Sent")]
    [InlineData("Skipped", "Not sent")]
    [InlineData("Failed", "Failed")]
    [InlineData("SomethingElse", "SomethingElse")]
    public void StateLabel_CoversEveryStatus(string status, string expected) =>
        Assert.Equal(expected, NotificationSendDisplay.RecipientStateLabel(status));

    [Theory]
    [InlineData("Pending")]
    [InlineData("Sending")]
    [InlineData("Sent")]
    [InlineData("Skipped")]
    [InlineData("Failed")]
    public void StateTag_ReturnsATagClassForEveryKnownStatus(string status) =>
        Assert.StartsWith("govuk-tag--", NotificationSendDisplay.RecipientStateTag(status));

    [Theory]
    [InlineData("SendCancelled", "The send was stopped")]
    [InlineData("Suppressed", "Emails to this address are turned off")]
    [InlineData("PageRemoved", "The page was deleted before this was sent")]
    [InlineData("NoTemplate", "No email template to send")]
    [InlineData("TemplateMissing", "No email template to send")]
    [InlineData("DuplicateAddress", "Another subscriber on this send has the same address")]
    [InlineData("Erased", "The address was erased before this was sent")]
    [InlineData("Unsubscribed", "The person stopped following the page before this was sent")]
    [InlineData("HeldForDigest", "Goes in the person's daily or weekly summary")]
    [InlineData("SomeFutureReason", "SomeFutureReason")]
    [InlineData(null, null)]
    public void SkipReasonText_CoversEveryReason(string? reason, string? expected) =>
        Assert.Equal(expected, NotificationSendDisplay.SkipReasonText(reason));

    [Fact]
    public void SkipReasonText_Suppressed_DoesNotClaimABounce()
    {
        // The literal carries no reason of its own, and a manual turn-off is not a failed
        // delivery, so the text must not say "failed deliveries" for every suppressed row.
        Assert.DoesNotContain("failed", NotificationSendDisplay.SkipReasonText("Suppressed"));
        Assert.DoesNotContain("bounce", NotificationSendDisplay.SkipReasonText("Suppressed"));
    }

    [Fact]
    public void EverySkipReasonTheBranchWrites_HasPlainEnglishText()
    {
        var root = FindSolutionRoot();
        var srcDir = Path.Combine(root, "src");
        // MarkSkippedAsync(id, "reason") calls, and skip_reason = 'Reason' literals written by raw
        // SQL (CancelAsync, SettleAsync). MarkFailedAsync's own literals are error text, not a
        // recipient state reason, so they are deliberately not scanned here.
        var callPattern = new Regex("MarkSkippedAsync\\([^,]+,\\s*\"([A-Za-z]+)\"");
        var sqlPattern = new Regex("skip_reason\\s*=\\s*'([A-Za-z]+)'");
        var fluentPattern = new Regex("SkipReason,\\s*\"([A-Za-z]+)\"");

        var reasons = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(srcDir, "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in callPattern.Matches(text)) reasons.Add(m.Groups[1].Value);
            foreach (Match m in sqlPattern.Matches(text)) reasons.Add(m.Groups[1].Value);
            foreach (Match m in fluentPattern.Matches(text)) reasons.Add(m.Groups[1].Value);
        }

        Assert.NotEmpty(reasons);
        foreach (var reason in reasons)
        {
            Assert.NotEqual(reason, NotificationSendDisplay.SkipReasonText(reason));
        }
    }

    // The scan above reads string literals, so a reason passed by constant name is not seen. The
    // constants of the class are listed by reflection to cover those.
    [Fact]
    public void EverySkipReasonConstant_HasPlainEnglishText()
    {
        var constants = typeof(NotificationRecipientStates)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

        Assert.NotEmpty(constants);
        foreach (var reason in constants)
        {
            Assert.NotEqual(reason, NotificationSendDisplay.SkipReasonText(reason));
        }
    }

    [Theory]
    [InlineData(null, RecipientStateFilter.All)]
    [InlineData("", RecipientStateFilter.All)]
    [InlineData("bogus", RecipientStateFilter.All)]
    [InlineData("failed", RecipientStateFilter.Failed)]
    [InlineData("not-sent", RecipientStateFilter.NotSent)]
    [InlineData("waiting", RecipientStateFilter.Waiting)]
    [InlineData("sent", RecipientStateFilter.Sent)]
    public void ParseFilter_RoundTripsThroughToQueryValue(string? value, RecipientStateFilter expected)
    {
        var parsed = NotificationRecipientStates.ParseFilter(value);
        Assert.Equal(expected, parsed);

        if (expected != RecipientStateFilter.All || string.IsNullOrEmpty(value))
        {
            var roundTripped = NotificationRecipientStates.ParseFilter(
                NotificationRecipientStates.ToQueryValue(parsed));
            Assert.Equal(parsed, roundTripped);
        }
    }

    // The notification module in Application holds no presentation: the GOV.UK tag classes and
    // the words an admin reads are in the Web project.
    [Fact]
    public void TheApplicationNotificationModule_HoldsNoGovUkClasses()
    {
        var dir = Path.Combine(FindSolutionRoot(), "src", "DfE.CheckPerformanceData.Application", "Notifications");

        var offenders = Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(file => File.ReadAllText(file).Contains("govuk-", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();

        Assert.Empty(offenders);
    }

    private static string FindSolutionRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (dir.GetFiles("*.slnx").Length > 0 || dir.GetDirectories("src").Length > 0)
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not find the solution root.");
    }
}
