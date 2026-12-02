using DfE.CheckPerformanceData.Application.RulesEngine;

namespace DfE.CheckPerformanceData.Application.UnitTests.RulesEngine;

public sealed class DecisionTraceJsonTests
{
    [Theory]
    [InlineData(DecisionStatus.AutoApproved)]
    [InlineData(DecisionStatus.AutoRejected)]
    [InlineData(DecisionStatus.Scrutiny)]
    public void ARulesStatus_SurvivesStorage(DecisionStatus status)
    {
        // AutoApproved is the enum's default, and the JSON leaves out default values.
        var trace = new DecisionTrace([new BranchTrace("R1", TraceResult.False, [], status)]);

        var read = DecisionTraceJson.TryParse(DecisionTraceJson.Serialize(trace));

        Assert.Equal(status, Assert.Single(read!.Branches).Status);
    }

    [Fact]
    public void AConditionsReasonAndWindowRelativeForm_SurviveStorage()
    {
        var condition = new ConditionTrace(TraceOperator.Gte, "schoolAdmissionDate", ["2023-09-01"],
            new TraceValue(TraceValueKind.Known, "2026-05-10"), TraceResult.True,
            WindowRelative: "firstSeptemberMinusYears", Reason: TraceReason.CountryNotInLookup);
        var trace = new DecisionTrace([new BranchTrace("R1", TraceResult.True, [condition], DecisionStatus.AutoApproved)]);

        var read = DecisionTraceJson.TryParse(DecisionTraceJson.Serialize(trace))!;

        var stored = Assert.Single(Assert.Single(read.Branches).Conditions);
        Assert.Equal("firstSeptemberMinusYears", stored.WindowRelative);
        Assert.Equal(TraceReason.CountryNotInLookup, stored.Reason);
    }
}
