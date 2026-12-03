using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.Application.Logging;
using DfE.CheckPerformanceData.Application.UnitTests.Common;
using DfE.CheckPerformanceData.Application.UnitTests.Web;
using DfE.CheckPerformanceData.Web.Diagnostics;
using Microsoft.AspNetCore.Http;

namespace DfE.CheckPerformanceData.Application.UnitTests.Alerts;

// The rule files in docs/alerts/ name log events and properties as text. Nothing else checks them
// against the code, so a rename in the code would leave an alert that never fires. This test reads
// the files as text, because the repo has no YAML package.
public sealed partial class AlertRuleFilesTests
{
    private const int RuleFileCount = 5;
    private const string QueryKeyLine = "query_key: app.Queue";
    private const string PropertyPrefix = "app.";
    private static readonly string[] HealthCheckEventNames = ["HealthCheckEnd", "HealthCheckError"];

    [Fact]
    public void The_rule_files_are_the_five_documented_rules()
    {
        Assert.Equal(RuleFileCount, RuleFiles().Length);
    }

    [Fact]
    public void Every_event_name_in_a_rule_is_an_operational_log_event_or_a_health_check_event()
    {
        string[] known =
        [
            OperationalLog.ProcessingFailed.Name!,
            OperationalLog.DeadLettered.Name!,
            OperationalLog.BacklogSustained.Name!,
            .. HealthCheckEventNames,
        ];

        var unknown = RuleFiles()
            .SelectMany(file => EventName().Matches(File.ReadAllText(file))
                .Select(m => (File: Path.GetFileName(file), Name: m.Groups["name"].Value)))
            .Where(use => !known.Contains(use.Name))
            .Select(use => $"{use.File}: {use.Name}")
            .ToList();

        Assert.Empty(unknown);
    }

    [Theory]
    [InlineData("dead-letter.yaml")]
    [InlineData("queue-backlog.yaml")]
    public void A_queue_rule_groups_its_alerts_by_queue(string fileName)
    {
        var lines = File.ReadAllLines(RulePath(fileName));

        Assert.Contains(QueryKeyLine, lines);
    }

    [Fact]
    public void The_dead_letter_rule_reads_only_properties_that_its_log_entry_writes()
    {
        var logger = new RecordingLogger<AlertRuleFilesTests>();
        logger.MessageDeadLettered(Guid.NewGuid(), "queue", 1, "failure");

        AssertRuleReadsOnly("dead-letter.yaml", Assert.Single(logger.Entries));
    }

    [Fact]
    public void The_queue_backlog_rule_reads_only_properties_that_its_log_entry_writes()
    {
        var logger = new RecordingLogger<AlertRuleFilesTests>();
        logger.QueueBacklogSustained("queue", 1, 1, TimeSpan.FromMinutes(1));

        AssertRuleReadsOnly("queue-backlog.yaml", Assert.Single(logger.Entries));
    }

    [Fact]
    public void The_web_5xx_rule_matches_properties_that_the_request_log_sets()
    {
        var query = File.ReadAllLines(RulePath("web-5xx.yaml")).Single(l => l.TrimStart().StartsWith("query:", StringComparison.Ordinal));
        var diagnosticContext = new RequestLogEnrichmentTests.RecordingDiagnosticContext();
        RequestLogEnrichment.Enrich(diagnosticContext, new DefaultHttpContext());

        Assert.Contains("app.StatusCode:>=500", query);
        Assert.Contains("_exists_:app.RequestMethod", query);
        Assert.Contains("StatusCode", diagnosticContext.Properties.Keys);
        Assert.Contains("RequestMethod", diagnosticContext.Properties.Keys);
    }

    private static void AssertRuleReadsOnly(string fileName, RecordedLog entry)
    {
        var lines = File.ReadAllLines(RulePath(fileName));

        var read = AlertTextArgs(lines).Append(QueryKeyProperty(lines)).ToList();

        Assert.NotEmpty(read);
        Assert.All(read, name => Assert.Contains(name, entry.PropertyNames));
    }

    private static IEnumerable<string> AlertTextArgs(string[] lines) =>
        lines.SkipWhile(l => l != "alert_text_args:")
            .Skip(1)
            .TakeWhile(l => l.TrimStart().StartsWith("- ", StringComparison.Ordinal))
            .Select(l => PropertyName(l.TrimStart()[2..].Trim()));

    private static string QueryKeyProperty(string[] lines) =>
        PropertyName(lines.Single(l => l.StartsWith("query_key:", StringComparison.Ordinal))["query_key:".Length..].Trim());

    private static string PropertyName(string field)
    {
        Assert.StartsWith(PropertyPrefix, field);
        return field[PropertyPrefix.Length..];
    }

    private static string[] RuleFiles() => Directory.GetFiles(AlertsDirectory, "*.yaml");

    private static string RulePath(string fileName) => Path.Combine(AlertsDirectory, fileName);

    private static string AlertsDirectory => Path.Combine(RepoRoot, "docs", "alerts");

    [GeneratedRegex("""app\.EventId\.Name:"(?<name>[^"]+)""")]
    private static partial Regex EventName();

    // This file is tests/DfE.CheckPerformanceData.UnitTests/Alerts/<this>.cs: the repo root is
    // three levels up. CallerFilePath, not AppContext.BaseDirectory, so `dotnet test -o` still works.
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFilePath())!, "..", "..", ".."));

    private static string ThisFilePath([CallerFilePath] string path = "") => path;
}
