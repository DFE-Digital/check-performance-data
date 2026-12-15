using DfE.CheckPerformanceData.Application.Analytics;
using DfE.CheckPerformanceData.Application.Observability;
using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Application.RequestSubmission;
using DfE.CheckPerformanceData.Application.RulesEngine;
using DfE.CheckPerformanceData.Domain.Enums;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.RulesEngineWorker.Consumers;

/// <summary>
/// Consumes change-request messages: parses the request, evaluates it against the
/// current rule set, persists the decision and status to the matching
/// <see cref="Persistence.Entities.ChangeRequest"/> (ProcessingStatus = Decided), atomically with
/// the de-queue. It never talks to Zendesk and never enqueues a ticket message: the close sweep
/// does that once the checking exercise closes (#536).
/// A mapping or evaluation failure routes to a synthetic Scrutiny decision that is
/// still persisted, so a fault never silently auto-approves or auto-rejects.
/// </summary>
public sealed class RulesConsumer : ConsumerBase
{
    private readonly IRulesProvider _rulesProvider;
    private readonly IRulesEngine _rulesEngine;
    private readonly IRuleContextMapper _contextMapper;
    
    private readonly IPortalDbContext? _dbContext;
    private readonly IAnalyticsService? _analytics;
    private readonly ILogger _logger;

    // Test constructor: collaborators are injected directly. Internal so the DI
    // container only ever sees the public hosting constructor below.
    internal RulesConsumer(
        IQueueService queueService,
        IRulesProvider rulesProvider,
        IRulesEngine rulesEngine,
        IRuleContextMapper contextMapper,
        IPortalDbContext dbContext,
        IAnalyticsService? analytics = null)
        : this(queueService, rulesProvider, rulesEngine, contextMapper, dbContext, metricsSink: null, analytics: analytics)
    {
    }

    // Test constructor variant that also wires the metrics sink so the post-ack record can
    // be exercised directly. Internal so DI never sees it.
    internal RulesConsumer(
        IQueueService queueService,
        IRulesProvider rulesProvider,
        IRulesEngine rulesEngine,
        IRuleContextMapper contextMapper,
        IPortalDbContext dbContext,
        IMetricsSink? metricsSink,
        IAnalyticsService? analytics = null)
        : base(queueService, Options.Create(new QueueOptions()), NullLogger<RulesConsumer>.Instance)
    {
        _dbContext = dbContext;
        _analytics = analytics;
        _rulesProvider = rulesProvider;
        _rulesEngine = rulesEngine;
        _contextMapper = contextMapper;
        _logger = NullLogger<RulesConsumer>.Instance;
        UseMetricsSink(metricsSink);
    }

    // Hosting constructor: scoped collaborators (queue + DbContext) are resolved
    // per message from a fresh scope; the rules engine collaborators are singletons.
    public RulesConsumer(
        IServiceScopeFactory scopeFactory,
        IRulesProvider rulesProvider,
        IRulesEngine rulesEngine,
        IRuleContextMapper contextMapper,
        IOptions<QueueOptions> options,
        ILogger<RulesConsumer> logger)
        : base(scopeFactory, options, logger)
    {
        _rulesProvider = rulesProvider;
        _rulesEngine = rulesEngine;
        _contextMapper = contextMapper;
        _logger = logger;
    }

    protected override string QueueName => QueueOptions.RulesEngineQueue;

    // Upper bound on the stored trace JSON. The engine limits the number of conditions and the
    // length of each value, so a real trace stays well under it. The limit is a last guard: an
    // outsized trace must not fail the write and re-queue a message whose decision is made.
    internal const int MaxPersistedTraceChars = 100_000;

    // The decision and rules version are only known once ProcessAsync has evaluated the message,
    // but the metric is recorded by the base loop after via DescribeMetric. The base loop
    // processes one message at a time per consumer instance and records immediately after
    // processing, so stashing the most recent outcome here and attaching it when the reference
    // matches lets the decision flow through to the metric row without reparsing or re-evaluating.
    private (string Reference, string DecisionStatus, string? RulesVersion)? _lastOutcome;

    protected override MetricDescription? DescribeMetric(string payload, bool deadLettered)
    {
        var parsed = RequestDocumentParser.Parse(payload);
        if (parsed is null)
        {
            return null;
        }

        // A dead-letter never produced a decision; the rules-evaluated path attaches the outcome
        // captured during ProcessAsync, but only when it belongs to this same reference.
        var outcome = !deadLettered && _lastOutcome is { } o && o.Reference == parsed.ReferenceNumber
            ? o
            : default;

        return new MetricDescription(
            MetricStages.RulesEvaluated,
            parsed.ReferenceNumber,
            DecisionStatus: outcome.DecisionStatus,
            RulesVersion: outcome.RulesVersion);
    }

    protected override Task ProcessMessageBodyAsync(
        string messageBody, IServiceProvider? services, CancellationToken cancellationToken)
    {
        var dbContext = services?.GetRequiredService<IPortalDbContext>() ?? _dbContext!;
        // Analytics is observability, not a hard dependency: resolve optionally so a host
        // that has not registered it (or a unit test that does not care) simply skips emission.
        var analytics = services?.GetService<IAnalyticsService>() ?? _analytics;
        return ProcessAsync(messageBody, dbContext, analytics, cancellationToken);
    }

    public override Task ProcessMessageBodyAsync(string messageBody, CancellationToken cancellationToken) =>
        ProcessAsync(messageBody, _dbContext!, _analytics, cancellationToken);

    private async Task ProcessAsync(
        string messageBody, IPortalDbContext dbContext,
        IAnalyticsService? analytics, CancellationToken cancellationToken)
    {
        var parsed = RequestDocumentParser.Parse(messageBody)
            ?? throw new InvalidOperationException("Failed to parse message.");

        var snapshot = _rulesProvider.Current;
        var rulesVersion = snapshot.Version;
        RuleContext? context = null;
        Decision decision;
        try
        {
            context = _contextMapper.Map(parsed);
            decision = _rulesEngine.Evaluate(snapshot.Rules, context, snapshot.Lookups);
        }
        catch (RuleContextMappingException ex)
        {
            _logger.LogError(ex,
                "Mapper rejected message for Reference={Reference}; routing to Scrutiny.", parsed.ReferenceNumber);
            decision = Decision.SyntheticScrutiny("_mapper_error", ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Engine threw for Reference={Reference}; routing to Scrutiny.", parsed.ReferenceNumber);
            decision = Decision.SyntheticScrutiny("_engine_error", ex.GetType().Name + ": " + ex.Message);
        }

        // A message with no PupilData exercise start date cannot resolve any window-relative
        // rule date (#800), so every branch carrying one leaves the request to manual
        // handling. That is the intended fail-closed behaviour, but a producer that stopped
        // sending the field would otherwise show up only as a rise in Scrutiny decisions; the
        // warning makes it visible. Only a rule set that actually uses relative dates is
        // affected, so an anchorless message under a fixed-date rule set stays quiet.
        if (WarnsAboutUnresolvableRelativeDates(snapshot, context))
        {
            _logger.LogWarning(
                "Message for Reference={Reference} has no PupilData exercise start date; " +
                "window-relative rule dates could not be resolved, so branches comparing " +
                "window-relative dates left the request to manual handling.",
                parsed.ReferenceNumber);
        }

        _logger.LogInformation(
            "Decision={Status} Outcome={Outcome} Rule={Rule} RulesVersion={Version} Reference={Reference} RulesTried={RulesTried}",
            decision.Status,
            decision.OutcomeKey,
            decision.MatchedRuleId,
            rulesVersion,
            parsed.ReferenceNumber,
            TraceSummary(decision.Trace));

        // Capture the outcome so the post-ack metric record (DescribeMetric) can attach the
        // decision status and rules version for this reference.
        _lastOutcome = (parsed.ReferenceNumber, decision.Status.ToString(), rulesVersion);

        var decisionTrace = SerializeTrace(decision.Trace);

        await dbContext.ExecuteInTransactionAsync(async () =>
        {
            // Only an undecided row takes the decision (#536). A redelivery that arrives after the
            // close sweep has queued the request, or after its ticket exists, changes nothing: the
            // decision on the row is the one the ticket was, or will be, built from. The query
            // filters hide a request in a deleted window, so it changes nothing there either. A
            // restore of the window puts the request on this queue again (IDeletedWindowService).
            await dbContext.ChangeRequests
                .Where(r => r.ReferenceNumber == parsed.ReferenceNumber && r.ProcessingStatus == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Outcome, decision.Status)
                    .SetProperty(r => r.OutcomeKey, decision.OutcomeKey)
                    .SetProperty(r => r.MatchedRuleId, decision.MatchedRuleId)
                    .SetProperty(r => r.RulesVersion, rulesVersion)
                    .SetProperty(r => r.DecisionTrace, decisionTrace)
                    .SetProperty(r => r.DecidedAtUtc, DateTime.UtcNow)
                    .SetProperty(r => r.ProcessingStatus, ProcessingStatus.Decided),
                    cancellationToken);
        }, cancellationToken);

        // Emit the decision-mix analytics event after the decision is durably persisted —
        // never inside the transaction. Decision metadata only, no PII;
        // a synthetic (fallback) decision is marked by a '_'-prefixed MatchedRuleId.
        // Best-effort: a sink failure must never fail processing (which would re-queue/poison
        // the message) — the message has already been handled by this point.
        if (analytics is not null)
        {
            try
            {
                await analytics.TrackAsync(new RequestDecisionEvent
                {
                    DecisionStatus = decision.Status.ToString(),
                    OutcomeKey = decision.OutcomeKey,
                    MatchedRuleId = decision.MatchedRuleId,
                    RulesVersion = rulesVersion,
                    RequestTypeCode = parsed.RequestTypeCode,
                    CheckingWindowType = parsed.CheckingWindowType,
                    IsSyntheticFallback = decision.MatchedRuleId.StartsWith('_'),
                }, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Failed to emit analytics decision event for Reference={Reference}; continuing.",
                    parsed.ReferenceNumber);
            }
        }
    }

    /// <summary>
    /// True when the message carries no PupilData exercise start date and the current rule
    /// set uses at least one window-relative date (#800): every branch comparing a
    /// window-relative date then leaves the request to manual handling, and a warning makes
    /// that visible (see ProcessAsync).
    /// </summary>
    internal static bool WarnsAboutUnresolvableRelativeDates(RulesSnapshot snapshot, RuleContext? context) =>
        context is { PupilDataStartDate: null } && snapshot.Rules.UsesWindowRelativeDates();

    // The rule ids and results only, for the log. The full trace holds answer values, which are
    // personal data, so it never goes to the log (AGENTS.md). The admin page reads the stored JSON.
    internal static string TraceSummary(DecisionTrace trace) =>
        trace.Branches.Count == 0
            ? "(no rules tried)"
            : string.Join(", ", trace.Branches.Select(b => $"{b.RuleId}={ResultText(b.Result)}"));

    private static string ResultText(TraceResult result) => result switch
    {
        TraceResult.True => "true",
        TraceResult.False => "false",
        _ => "unknown"
    };

    // The trace as JSON for storage (#882). An empty trace is stored as null. When the JSON is
    // too long, the earliest rules are dropped first, so the rule that matched always stays.
    internal static string? SerializeTrace(DecisionTrace trace)
    {
        if (trace is null || trace.IsEmpty)
        {
            return null;
        }

        var json = DecisionTraceJson.Serialize(trace);
        var branches = trace.Branches.ToList();
        while (json.Length > MaxPersistedTraceChars && branches.Count > 1)
        {
            branches.RemoveAt(0);
            json = DecisionTraceJson.Serialize(trace with { Branches = branches, Truncated = true });
        }

        // A synthetic decision has only a note. Shorten the note until the JSON fits. JSON
        // escaping can make a character up to six characters long, so the note length alone
        // does not tell how long the JSON is.
        if (json.Length > MaxPersistedTraceChars && branches.Count == 0)
        {
            var note = trace.Note ?? string.Empty;
            note = note[..Math.Min(note.Length, MaxPersistedTraceChars / 2)];
            json = DecisionTraceJson.Serialize(new DecisionTrace([], note, Truncated: true));
            while (json.Length > MaxPersistedTraceChars && note.Length > 0)
            {
                note = note[..(note.Length / 2)];
                json = DecisionTraceJson.Serialize(new DecisionTrace([], note, Truncated: true));
            }
            return json;
        }

        // One rule alone is still too long: keep its id and result, without its conditions.
        if (json.Length > MaxPersistedTraceChars)
        {
            var last = trace.Branches[^1] with { Conditions = [] };
            json = DecisionTraceJson.Serialize(new DecisionTrace([last], Truncated: true));
        }

        return json;
    }
}
