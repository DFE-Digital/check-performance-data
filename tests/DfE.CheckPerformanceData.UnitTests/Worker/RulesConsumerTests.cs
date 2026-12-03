using DfE.CheckPerformanceData.Application.Analytics;
using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Application.RulesEngine;
using DfE.CheckPerformanceData.Application.ZendeskClient;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.RulesEngineWorker.Consumers;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Worker;

public sealed class RulesConsumerTests
{
    private const string ValidMessage = """
    {
        "ChangeRequestId": "11111111-2222-3333-4444-555555555555",
        "ReferenceNumber": "REF-001",
        "SubmittedAt": "2026-06-10T00:00:00Z",
        "SubmittedBy": { "UserId": "u1", "DisplayName": "Test User" },
        "CheckingWindowId": "11111111-1111-1111-1111-111111111111",
        "CheckingWindowType": "Spring",
        "RequestTypeCode": "not-on-roll",
        "School": { "Urn": "100000", "Name": "Test School" },
        "Pupil": {
            "Id": "p1", "CypmdId": "c1", "Firstname": "Ann", "Surname": "Bell",
            "DateOfBirth": "2015-01-01", "Sex": "F", "Age": 9, "Upn": "X123"
        },
        "Answers": []
    }
    """;

    private readonly IQueueService _queueService = Substitute.For<IQueueService>();
    private readonly IRulesProvider _rulesProvider = Substitute.For<IRulesProvider>();
    private readonly IRulesEngine _rulesEngine = Substitute.For<IRulesEngine>();
    private readonly IRuleContextMapper _contextMapper = Substitute.For<IRuleContextMapper>();
    private readonly IPortalDbContext _dbContext = Substitute.For<IPortalDbContext>();

    // The Zendesk service is held only to assert it is NEVER invoked by the Rules
    // consumer. The consumer is constructed without it on purpose.
    private readonly IZendeskService _zendesk = Substitute.For<IZendeskService>();

    private RulesConsumer CreateConsumer() =>
        new(_queueService, _rulesProvider, _rulesEngine, _contextMapper, _dbContext);

    // --- Rules consumer makes NO Zendesk call (SC10) ---

    [Fact]
    public async Task ProcessMessage_DoesNotCallZendesk()
    {
        // A non-null rules snapshot + decision are prerequisites for processing to run at all
        // (the consumer reads snapshot.Version unconditionally); the decision content is irrelevant here.
        StubDecision(new Decision(DecisionStatus.AutoApproved, "AutoApproved-outcome", "R-1", DecisionTrace.Empty));
        var consumer = CreateConsumer();

        await consumer.ProcessMessageBodyAsync(ValidMessage, CancellationToken.None);

        await _zendesk.DidNotReceive().CreateTicketAsync(Arg.Any<CreateTicketRequestDto>());
        Assert.Empty(_zendesk.ReceivedCalls());
    }

    // --- Rules consumer persists the decision + status in the dequeue transaction (D-10) ---

    [Fact]
    public async Task ProcessMessage_PersistsDecisionInTransaction()
    {
        StubDecision(new Decision(DecisionStatus.AutoApproved, "AutoApproved-outcome", "R-1", DecisionTrace.Empty));
        var consumer = CreateConsumer();

        await consumer.ProcessMessageBodyAsync(ValidMessage, CancellationToken.None);

        await _dbContext.Received().ExecuteInTransactionAsync(Arg.Any<Func<Task>>(), Arg.Any<CancellationToken>());
    }

    // --- Decision-mix analytics: the consumer emits a non-PII RequestDecisionEvent per message ---

    [Fact]
    public async Task ProcessMessage_EmitsRequestDecisionEvent_WithDecisionMetadata()
    {
        var analytics = Substitute.For<IAnalyticsService>();
        StubDecision(new Decision(DecisionStatus.AutoApproved, "Deceased", "EAL-1", DecisionTrace.Empty));
        var consumer = CreateConsumer(analytics);

        await consumer.ProcessMessageBodyAsync(ValidMessage, CancellationToken.None);

        // Non-PII decision metadata, sourced from the decision, the rules snapshot, and the
        // parsed document. RequestTypeCode/CheckingWindowType come from ValidMessage;
        // RulesVersion from the stubbed snapshot.
        await analytics.Received(1).TrackAsync(
            Arg.Is<RequestDecisionEvent>(e =>
                e.DecisionStatus == "AutoApproved" &&
                e.OutcomeKey == "Deceased" &&
                e.MatchedRuleId == "EAL-1" &&
                e.RulesVersion == "v1" &&
                e.RequestTypeCode == "not-on-roll" &&
                e.CheckingWindowType == "Spring" &&
                !e.IsSyntheticFallback),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessMessage_MarksDecisionEventSynthetic_WhenRuleIdIsFallback()
    {
        // Fallback decisions (mapper/engine error, unmatched outcome) carry a '_'-prefixed
        // MatchedRuleId; the event flags them so the metric can separate genuine rule
        // outcomes from error fallbacks.
        var analytics = Substitute.For<IAnalyticsService>();
        StubDecision(new Decision(DecisionStatus.Scrutiny, "_unknown", "_engine_error", DecisionTrace.Empty));
        var consumer = CreateConsumer(analytics);

        await consumer.ProcessMessageBodyAsync(ValidMessage, CancellationToken.None);

        await analytics.Received(1).TrackAsync(
            Arg.Is<RequestDecisionEvent>(e => e.IsSyntheticFallback && e.DecisionStatus == "Scrutiny"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessMessage_StillPersists_WhenAnalyticsThrows()
    {
        // Analytics is observability; a sink failure must not throw out of processing (which
        // would leave the message to be retried/poisoned) nor undo the decision that was
        // already persisted in the dequeue transaction.
        var analytics = Substitute.For<IAnalyticsService>();
        analytics.TrackAsync(Arg.Any<AnalyticsEvent>(), Arg.Any<CancellationToken>())
            .Returns(_ => throw new InvalidOperationException("analytics sink down"));
        StubDecision(new Decision(DecisionStatus.Scrutiny, "k", "r", DecisionTrace.Empty));
        var consumer = CreateConsumer(analytics);

        // Does not throw.
        await consumer.ProcessMessageBodyAsync(ValidMessage, CancellationToken.None);

        await _dbContext.Received().ExecuteInTransactionAsync(Arg.Any<Func<Task>>(), Arg.Any<CancellationToken>());
    }

    // --- A message without a PupilData start date warns when the rules use relative dates (#800) ---

    [Fact]
    public void Warns_WhenAnchorMissing_AndRulesUseRelativeDates()
    {
        var snapshot = new RulesSnapshot(RuleSetWithRelativeDate(), Lookups.Empty, "v1", DateTimeOffset.UtcNow, RulesHealth.Healthy);

        Assert.True(RulesConsumer.WarnsAboutUnresolvableRelativeDates(
            snapshot, new RuleContext("Deceased", "KS4June", new Dictionary<string, FieldValue>(), null)));
    }

    [Fact]
    public void DoesNotWarn_WhenAnchorPresent()
    {
        var snapshot = new RulesSnapshot(RuleSetWithRelativeDate(), Lookups.Empty, "v1", DateTimeOffset.UtcNow, RulesHealth.Healthy);

        Assert.False(RulesConsumer.WarnsAboutUnresolvableRelativeDates(
            snapshot, new RuleContext("Deceased", "KS4June", new Dictionary<string, FieldValue>(), new DateOnly(2026, 1, 1))));
    }

    [Fact]
    public void DoesNotWarn_WhenRulesHaveNoRelativeDates()
    {
        var rules = new RuleSet("v1", DateTimeOffset.UtcNow, new[]
        {
            new OutcomeRules("Deceased", "Deceased", new[]
            {
                new RuleBranch("D1", DecisionStatus.AutoApproved,
                    new Predicate.FieldEq("checkingWindowType", new FieldValue.Str("KS4June"))),
                new RuleBranch("D2", DecisionStatus.Scrutiny, Predicate.Otherwise.Instance),
            }),
        });
        var snapshot = new RulesSnapshot(rules, Lookups.Empty, "v1", DateTimeOffset.UtcNow, RulesHealth.Healthy);

        Assert.False(RulesConsumer.WarnsAboutUnresolvableRelativeDates(
            snapshot, new RuleContext("Deceased", "KS4June", new Dictionary<string, FieldValue>(), null)));
    }

    [Fact]
    public void DoesNotWarn_WhenTheMapperNeverBuiltAContext()
    {
        var snapshot = new RulesSnapshot(RuleSetWithRelativeDate(), Lookups.Empty, "v1", DateTimeOffset.UtcNow, RulesHealth.Healthy);

        Assert.False(RulesConsumer.WarnsAboutUnresolvableRelativeDates(snapshot, null));
    }

    private static RuleSet RuleSetWithRelativeDate() => new("v1", DateTimeOffset.UtcNow, new[]
    {
        new OutcomeRules("Deceased", "Deceased", new[]
        {
            new RuleBranch("D1", DecisionStatus.AutoApproved,
                new Predicate.FieldCompare("dateOfRemoval", CompareOp.Gte,
                    new FieldValue.RelativeDate(new RelativeDateSpec.FirstSeptemberMinusYears(4)))),
            new RuleBranch("D2", DecisionStatus.Scrutiny, Predicate.Otherwise.Instance),
        }),
    });

    // --- The decision trace is persisted so the reason survives the worker process ---

    [Fact]
    public void SerializeTrace_StoresTheTraceAsJsonThatReadsBack()
    {
        var trace = new DecisionTrace(
        [
            new BranchTrace("R1", TraceResult.False,
            [
                new ConditionTrace(TraceOperator.Eq, "checkingWindowType", ["\"KS2\""],
                    new TraceValue(TraceValueKind.Known, "\"KS4June\""), TraceResult.False),
            ]),
        ]);

        var stored = RulesConsumer.SerializeTrace(trace);

        Assert.Equal(trace.ToLines(), DecisionTraceJson.TryParse(stored)!.ToLines());
    }

    [Fact]
    public void SerializeTrace_ReturnsNull_ForAnEmptyTrace()
    {
        // Null, not "": the admin page shows "No trace recorded" for both.
        Assert.Null(RulesConsumer.SerializeTrace(DecisionTrace.Empty));
    }

    [Fact]
    public void SerializeTrace_DropsTheEarliestRulesFirst_WhenTheTraceIsTooLong()
    {
        // A free-text answer can make a value long. The rule that matched is last, and it stays.
        var longValue = new TraceValue(TraceValueKind.Known, new string('x', 30_000));
        var branches = Enumerable.Range(0, 5)
            .Select(i => new BranchTrace($"R{i}", TraceResult.False,
                [new ConditionTrace(TraceOperator.Eq, "f", ["\"a\""], longValue, TraceResult.False)]))
            .Append(new BranchTrace("OW", TraceResult.True,
                [new ConditionTrace(TraceOperator.Otherwise, null, [], null, TraceResult.True)], DecisionStatus.Scrutiny, IsDefault: true))
            .ToList();

        var stored = RulesConsumer.SerializeTrace(new DecisionTrace(branches))!;
        var read = DecisionTraceJson.TryParse(stored)!;

        Assert.True(stored.Length <= RulesConsumer.MaxPersistedTraceChars);
        Assert.True(read.Truncated);
        Assert.Equal("OW", read.Branches[^1].RuleId);
        Assert.True(read.Branches.Count < branches.Count);
    }

    [Fact]
    public void SerializeTrace_KeepsASyntheticFallbackReason()
    {
        // A mapper or engine fault still has a reason worth recording — it is the only
        // explanation an admin gets for a synthetic Scrutiny.
        var decision = Decision.SyntheticScrutiny("_mapper_error", "Could not parse 'not-a-date'.");

        var read = DecisionTraceJson.TryParse(RulesConsumer.SerializeTrace(decision.Trace))!;

        Assert.Equal("Could not parse 'not-a-date'.", read.Note);
    }

    [Fact]
    public void SerializeTrace_FitsAnEscapedNote_WithoutThrowing()
    {
        // Each apostrophe escapes to six characters in JSON, so 20,000 of them make a note
        // longer than the limit, although the note itself is shorter than half the limit.
        var note = new string('\'', 20_000);

        var stored = RulesConsumer.SerializeTrace(new DecisionTrace([], note));

        Assert.NotNull(stored);
        Assert.True(stored.Length <= RulesConsumer.MaxPersistedTraceChars);
        Assert.True(DecisionTraceJson.TryParse(stored)!.Truncated);
    }

    [Fact]
    public void TraceSummary_HasRuleIdsAndResults_AndNoAnswerValues()
    {
        // The log must not hold personal data (AGENTS.md). The admin page reads the stored JSON.
        var trace = new DecisionTrace(
        [
            new BranchTrace("EAL-ACC", TraceResult.False,
                [new ConditionTrace(TraceOperator.Gte, "schoolAdmissionDate", ["2023-09-01"],
                    new TraceValue(TraceValueKind.Known, "2023-08-31"), TraceResult.False)]),
            new BranchTrace("EAL-DEF", TraceResult.True,
                [new ConditionTrace(TraceOperator.Otherwise, null, [], null, TraceResult.True)], DecisionStatus.Scrutiny, IsDefault: true),
        ]);

        var summary = RulesConsumer.TraceSummary(trace);

        Assert.Equal("EAL-ACC=false, EAL-DEF=true", summary);
    }

    [Fact]
    public void TraceSummary_LeavesOutTheNote()
    {
        // A mapper note can quote an answer.
        var summary = RulesConsumer.TraceSummary(new DecisionTrace([], "Could not parse '14/03/2023'."));

        Assert.Equal("(no rules tried)", summary);
    }

    private RulesConsumer CreateConsumer(IAnalyticsService analytics) =>
        new(_queueService, _rulesProvider, _rulesEngine, _contextMapper, _dbContext, analytics: analytics);

    private void StubDecision(Decision decision)
    {
        _rulesProvider.Current.Returns(new RulesSnapshot(
            new RuleSet("v1", DateTimeOffset.UtcNow, []), Lookups.Empty, "v1", DateTimeOffset.UtcNow, RulesHealth.Healthy));
        _rulesEngine.Evaluate(Arg.Any<RuleSet>(), Arg.Any<RuleContext>(), Arg.Any<Lookups>()).Returns(decision);
    }
}
