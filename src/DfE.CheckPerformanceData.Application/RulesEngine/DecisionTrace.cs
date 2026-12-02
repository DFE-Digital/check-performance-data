using System.Globalization;

namespace DfE.CheckPerformanceData.Application.RulesEngine;

/// <summary>The three-valued result of one condition or one rule.</summary>
public enum TraceResult
{
    True,
    False,
    Unknown
}

/// <summary>The operator of one condition in the trace.</summary>
public enum TraceOperator
{
    Eq,
    Neq,
    In,
    Lt,
    Lte,
    Gt,
    Gte,
    IsKnownAndCertain,
    OfficialLanguageIs,
    Not,
    Otherwise
}

/// <summary>Why a condition is unknown, when the value of the field does not say it.</summary>
public enum TraceReason
{
    None,
    /// <summary>A comparison could not compare the two values.</summary>
    TypeMismatch,
    /// <summary>A window-relative date has no date in this window (#800).</summary>
    RelativeDateUnresolvable,
    /// <summary>The country code is not in the country-languages lookup (#994).</summary>
    CountryNotInLookup
}

/// <summary>How certain the value of a field was.</summary>
public enum TraceValueKind
{
    Known,
    Uncertain,
    Missing
}

/// <summary>
/// The value that a condition read from the request. <see cref="Text"/> is the value as the
/// engine renders it: a string in double quotes, a date as yyyy-MM-dd. For an uncertain value it
/// is the value the school believes. It is null for a missing value.
/// </summary>
public sealed record TraceValue(TraceValueKind Kind, string? Text)
{
    public static readonly TraceValue Missing = new(TraceValueKind.Missing, null);

    public string Render() => Kind switch
    {
        TraceValueKind.Known => Text ?? string.Empty,
        TraceValueKind.Uncertain => $"uncertain({Text})",
        _ => "unknown"
    };
}

/// <summary>
/// One condition that the engine evaluated.
/// </summary>
/// <param name="Operator">The operator.</param>
/// <param name="Field">The field name. For officialLanguageIs, the country field. Null for not and otherwise.</param>
/// <param name="Expected">The rendered value or values that the rule needs. For officialLanguageIs, the language.</param>
/// <param name="Actual">The value read from the request. Null for not and otherwise.</param>
/// <param name="Result">The result. When <paramref name="Negated"/> is true, this is the result after the negation.</param>
/// <param name="Negated">True when a not wraps this one condition directly.</param>
/// <param name="WindowRelative">The window-relative form of the rule's date (#800), for example
/// <c>firstSeptemberMinusYears</c>. <paramref name="Expected"/> holds the resolved date. Null for a
/// fixed literal.</param>
/// <param name="Reason">Why the condition is unknown, when the value does not say it.</param>
public sealed record ConditionTrace(
    TraceOperator Operator,
    string? Field,
    IReadOnlyList<string> Expected,
    TraceValue? Actual,
    TraceResult Result,
    bool Negated = false,
    string? WindowRelative = null,
    TraceReason Reason = TraceReason.None,
    bool Overruled = false);

/// <summary>One rule (branch) that the engine tried, with the conditions it evaluated.</summary>
/// <param name="Status">The status the rule gives when it applies. The plain-English
/// explanation uses it to say what each rule could have done (#995). It is nullable because the
/// trace JSON leaves out default values, and <see cref="DecisionStatus.AutoApproved"/> is the
/// enum's default: a non-nullable value would come back as the parameter default.</param>
/// <param name="IsDefault">True for the default rule ("otherwise"). The engine sets it from the
/// rule, so it stays true when the trace was cut short and the rule has no conditions.</param>
public sealed record BranchTrace(
    string RuleId,
    TraceResult Result,
    IReadOnlyList<ConditionTrace> Conditions,
    DecisionStatus? Status = null,
    bool IsDefault = false);

/// <summary>
/// The record of how the engine reached a decision (#882). It holds each rule that the engine
/// tried, in order. The last rule is the one that matched. A synthetic decision has no rules
/// and gives its reason in <see cref="Note"/>.
/// </summary>
public sealed record DecisionTrace(
    IReadOnlyList<BranchTrace> Branches,
    string? Note = null,
    bool Truncated = false)
{
    public static readonly DecisionTrace Empty = new([]);

    public static DecisionTrace FromNote(string note) => new([], note);

    public bool IsEmpty => Branches.Count == 0 && string.IsNullOrEmpty(Note);

    /// <summary>
    /// The trace as text lines for a developer: a header line for each rule, then its
    /// conditions, indented. The worker log and the "full trace" view on the admin page use it.
    /// </summary>
    public IReadOnlyList<string> ToLines()
    {
        var lines = new List<string>();
        if (!string.IsNullOrEmpty(Note))
            lines.Add(Note);

        for (var i = 0; i < Branches.Count; i++)
        {
            var branch = Branches[i];
            var matched = branch.Result == TraceResult.True && i == Branches.Count - 1;
            lines.Add($"{branch.RuleId} → {Text(branch.Result)}{(matched ? " (matched)" : string.Empty)}");
            foreach (var condition in branch.Conditions)
            {
                foreach (var line in Lines(condition))
                    lines.Add("  " + line);
            }
        }

        if (Truncated)
            lines.Add("... trace truncated.");

        return lines;
    }

    private static IEnumerable<string> Lines(ConditionTrace c)
    {
        if (c.Operator == TraceOperator.Otherwise)
        {
            yield return "otherwise → true";
            yield break;
        }

        if (c.Operator == TraceOperator.Not)
        {
            yield return $"not → {Text(c.Result)}";
            yield break;
        }

        // A negated leaf shows its own result first, then the result after the negation.
        var inner = c.Negated ? Negate(c.Result) : c.Result;
        yield return Leaf(c, inner);
        if (c.Negated)
            yield return $"not → {Text(c.Result)}";
    }

    private static string Leaf(ConditionTrace c, TraceResult result)
    {
        var actual = c.Actual ?? TraceValue.Missing;
        var got = c.Reason switch
        {
            TraceReason.TypeMismatch => $"type mismatch: got {actual.Render()}",
            TraceReason.RelativeDateUnresolvable => $"relative date unresolvable; got {actual.Render()}",
            TraceReason.CountryNotInLookup => $"{actual.Text?.Trim('"')} is not in the country-languages lookup",
            _ => $"got {actual.Render()}"
        };
        var expected = c.Expected.Count > 0 ? c.Expected[0] : string.Empty;
        if (c.WindowRelative is not null)
            expected = expected.Length > 0
                ? $"{expected} (window-relative: {c.WindowRelative})"
                : $"window-relative: {c.WindowRelative}";
        return c.Operator switch
        {
            TraceOperator.In => $"{c.Field} in [{string.Join(",", c.Expected)}] → {Text(result)} ({got})",
            TraceOperator.IsKnownAndCertain => $"isKnownAndCertain({c.Field}) → {Text(result)} ({got})",
            TraceOperator.OfficialLanguageIs =>
                $"officialLanguageIs('{expected}', {c.Field}) → {Text(result)} ({got})",
            _ => $"{c.Field} {Symbol(c.Operator)} {expected} → {Text(result)} ({got})"
        };
    }

    public static TraceResult Negate(TraceResult r) => r switch
    {
        TraceResult.True => TraceResult.False,
        TraceResult.False => TraceResult.True,
        _ => TraceResult.Unknown
    };

    private static string Text(TraceResult r) => r switch
    {
        TraceResult.True => "true",
        TraceResult.False => "false",
        _ => "unknown"
    };

    private static string Symbol(TraceOperator op) => op switch
    {
        TraceOperator.Eq => "==",
        TraceOperator.Neq => "!=",
        TraceOperator.Lt => "<",
        TraceOperator.Lte => "<=",
        TraceOperator.Gt => ">",
        TraceOperator.Gte => ">=",
        _ => op.ToString().ToLower(CultureInfo.InvariantCulture)
    };
}
