namespace DfE.CheckPerformanceData.Application.AdminRequests;

/// <summary>What one rule did for a request.</summary>
public enum RuleVerdict
{
    Applied,
    DidNotApply,
    CouldNotDecide
}

/// <summary>One rule the engine tried, with the conditions that gave its verdict, in plain words.</summary>
public sealed record RuleExplanation(string RuleId, RuleVerdict Verdict, IReadOnlyList<string> Reasons);

/// <summary>
/// Why the rules engine reached its decision, in plain words (#882). The admin request details
/// page shows it. <see cref="TraceLines"/> is the full trace for a developer.
/// </summary>
public sealed record DecisionExplanation(
    string Summary,
    IReadOnlyList<RuleExplanation> Rules,
    IReadOnlyList<string> TraceLines,
    bool Truncated);
