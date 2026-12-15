using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.Application.Logging;
using DfE.CheckPerformanceData.Application.UnitTests.Common;
using DfE.CheckPerformanceData.Application.UnitTests.Web;
using DfE.CheckPerformanceData.Web.Diagnostics;
using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Application.UnitTests.Worker;
using DfE.CheckPerformanceData.RulesEngineWorker.Health;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Application.UnitTests.Alerts;

// The rule files in docs/alerts/ name log events and properties as text. Nothing else checks them
// against the code, so a rename in the code would leave an alert that never fires. This test reads
// the files as text, because the repo has no YAML package.
public sealed partial class AlertRuleFilesTests
{
    private const int RuleFileCount = 5;
    private const string QueryKeyPrefix = "query_key: ";
    private const string QueueProperty = "app.Queue";
    private const string HealthCheckNameProperty = "app.HealthCheckName";
    private const string PropertyPrefix = "app.";
    private const string HealthCheckEndEvent = "HealthCheckEnd";
    private const string HealthCheckErrorEvent = "HealthCheckError";
    private const string FilebeatIndexLine = "index: \"filebeat-*\"";

    public static TheoryData<string, string[]> ExpectedEventNames => new()
    {
        { "dead-letter.yaml", [OperationalLog.DeadLettered.Name!] },
        { "queue-backlog.yaml", [OperationalLog.BacklogSustained.Name!] },
        { "zendesk-failures.yaml", [OperationalLog.ProcessingFailed.Name!] },
        { "worker-not-ready.yaml", [HealthCheckEndEvent, HealthCheckErrorEvent] },
        { "web-5xx.yaml", [] },
    };

    [Fact]
    public void The_rule_files_are_the_five_documented_rules()
    {
        Assert.Equal(RuleFileCount, RuleFiles().Length);
    }

    [Theory]
    [MemberData(nameof(ExpectedEventNames))]
    public void A_rule_matches_exactly_the_log_events_that_it_is_for(string fileName, string[] expected)
    {
        var actual = EventName().Matches(File.ReadAllText(RulePath(fileName)))
            .Select(m => m.Groups["name"].Value)
            .Distinct()
            .Order(StringComparer.Ordinal);

        Assert.Equal(expected.Order(StringComparer.Ordinal), actual);
    }

    [Theory]
    [InlineData("dead-letter.yaml", QueueProperty)]
    [InlineData("queue-backlog.yaml", QueueProperty)]
    [InlineData("worker-not-ready.yaml", HealthCheckNameProperty)]
    public void A_rule_groups_its_alerts_by_the_property_that_it_names(string fileName, string property)
    {
        var lines = File.ReadAllLines(RulePath(fileName));

        Assert.Contains(QueryKeyPrefix + property, lines);
    }

    [Fact]
    public void Every_rule_reads_only_the_filebeat_indices()
    {
        Assert.All(RuleFiles(), path => Assert.Contains(FilebeatIndexLine, File.ReadAllLines(path)));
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
    public void The_zendesk_rule_matches_the_zendesk_queue_and_a_property_that_its_log_entry_writes()
    {
        var query = QueryLine("zendesk-failures.yaml");
        var logger = new RecordingLogger<AlertRuleFilesTests>();
        logger.MessageProcessingFailed(new InvalidOperationException(), Guid.NewGuid(), QueueOptions.ZendeskQueue, 1);

        Assert.Contains($"{QueueProperty}:\"{QueueOptions.ZendeskQueue}\"", query);
        Assert.Contains(PropertyName(QueueProperty), Assert.Single(logger.Entries).PropertyNames);
    }

    [Fact]
    public async Task The_worker_readiness_rule_matches_what_the_framework_health_check_log_writes()
    {
        var query = QueryLine("worker-not-ready.yaml");
        var ended = await FrameworkEntryAsync(
            HealthCheckEndEvent, () => HealthCheckResult.Unhealthy("failed"));
        var errored = await FrameworkEntryAsync(
            HealthCheckErrorEvent, () => throw new InvalidOperationException("failed"));

        Assert.Contains($"app.HealthStatus:\"{nameof(HealthStatus.Unhealthy)}\"", query);
        Assert.Contains("HealthStatus", ended.PropertyNames);
        AssertRuleReadsOnly("worker-not-ready.yaml", ended, errored);
    }

    [Fact]
    public void The_web_5xx_rule_matches_properties_that_the_request_log_sets()
    {
        var query = QueryLine("web-5xx.yaml");
        var diagnosticContext = new RequestLogEnrichmentTests.RecordingDiagnosticContext();
        RequestLogEnrichment.Enrich(diagnosticContext, new DefaultHttpContext());

        // Logit's pipeline moves app.StatusCode to http.response.status_code.
        Assert.Contains("http.response.status_code:>=500", query);
        Assert.Contains("_exists_:app.RequestMethod", query);
        Assert.Contains("StatusCode", diagnosticContext.Properties.Keys);
        Assert.Contains("RequestMethod", diagnosticContext.Properties.Keys);
    }

    private static void AssertRuleReadsOnly(string fileName, params RecordedLog[] entries)
    {
        var lines = File.ReadAllLines(RulePath(fileName));

        var read = AlertTextArgs(lines).Append(QueryKeyProperty(lines)).ToList();

        Assert.NotEmpty(read);
        Assert.All(read, name => Assert.All(entries, entry => Assert.Contains(name, entry.PropertyNames)));
    }

    private static async Task<RecordedLog> FrameworkEntryAsync(string eventName, Func<HealthCheckResult> check)
    {
        using var provider = new WorkerReadinessLogContractTests.CapturingProvider();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(provider).SetMinimumLevel(LogLevel.Trace));
        services.AddHealthChecks().AddCheck("queue", check, tags: [WorkerHealthExtensions.ReadyTag]);
        await using var container = services.BuildServiceProvider();

        await container.GetRequiredService<HealthCheckService>().CheckHealthAsync();

        return Assert.Single(provider.Entries, e => e.EventId.Name == eventName);
    }

    private static string QueryLine(string fileName) =>
        File.ReadAllLines(RulePath(fileName)).Single(l => l.TrimStart().StartsWith("query:", StringComparison.Ordinal));

    private static IEnumerable<string> AlertTextArgs(string[] lines) =>
        lines.SkipWhile(l => l != "alert_text_args:")
            .Skip(1)
            .TakeWhile(l => l.TrimStart().StartsWith("- ", StringComparison.Ordinal))
            .Select(l => PropertyName(l.TrimStart()[2..].Trim()));

    private static string QueryKeyProperty(string[] lines) =>
        PropertyName(lines.Single(l => l.StartsWith(QueryKeyPrefix, StringComparison.Ordinal))[QueryKeyPrefix.Length..].Trim());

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
