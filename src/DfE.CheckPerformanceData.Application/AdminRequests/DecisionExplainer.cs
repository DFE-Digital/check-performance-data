using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.Application.RulesEngine;

namespace DfE.CheckPerformanceData.Application.AdminRequests;

/// <summary>
/// Turns a <see cref="DecisionTrace"/> into plain words for an admin (#882). Each rule gets a
/// verdict and the conditions that gave it. A rule that did not apply shows the condition that
/// stopped it. A rule that could not decide shows each condition with a missing or uncertain
/// answer. The rule that applied shows each condition that it met.
/// </summary>
public static partial class DecisionExplainer
{
    public static DecisionExplanation Explain(DecisionTrace trace)
    {
        var rules = trace.Branches
            .Select(b => new RuleExplanation(b.RuleId, Verdict(b.Result), Reasons(b)))
            .ToList();

        return new DecisionExplanation(Summary(trace, rules), rules, trace.ToLines(), trace.Truncated);
    }

    private static string Summary(DecisionTrace trace, IReadOnlyList<RuleExplanation> rules)
    {
        if (rules.Count == 0)
        {
            return string.IsNullOrEmpty(trace.Note)
                ? "The rules engine did not try any rule."
                : $"The rules engine did not try any rule. {trace.Note}";
        }

        var matched = rules[^1].Verdict == RuleVerdict.Applied ? trace.Branches[^1] : null;
        if (matched is null)
            return "No rule applied, so the request goes to scrutiny.";

        if (!matched.IsDefault)
            return $"Rule {matched.RuleId} decided the outcome, because it met its conditions.";

        var undecided = rules.Count(r => r.Verdict == RuleVerdict.CouldNotDecide);
        var summary = $"No other rule applied, so the default rule {matched.RuleId} decided the outcome.";
        return undecided switch
        {
            0 => summary,
            1 => summary + " 1 rule could not decide, because an answer is missing or not certain.",
            _ => summary + $" {undecided} rules could not decide, because an answer is missing or not certain."
        };
    }

    private static RuleVerdict Verdict(TraceResult result) => result switch
    {
        TraceResult.True => RuleVerdict.Applied,
        TraceResult.False => RuleVerdict.DidNotApply,
        _ => RuleVerdict.CouldNotDecide
    };

    // The conditions whose result is the same as the rule's result gave the verdict. The engine
    // stops a failed "all" at the condition that failed, so a failed rule usually has one. An
    // overruled option of a passed "any" did not decide anything, so it is not a reason.
    private static IReadOnlyList<string> Reasons(BranchTrace branch) =>
        branch.Conditions
            .Where(c => c.Result == branch.Result && !c.Overruled)
            .Select(Describe)
            .ToList();

    internal static string Describe(ConditionTrace c)
    {
        if (c.Operator == TraceOperator.Otherwise)
            return "This is the default rule. It applies when no earlier rule applies.";

        if (c.Operator == TraceOperator.Not)
            return $"The opposite of the conditions above is {Word(c.Result)}.";

        var label = FieldLabels.For(c.Field);
        var actual = c.Actual ?? TraceValue.Missing;
        var expected = c.Expected.Count > 0 ? c.Expected[0] : string.Empty;

        if (c.Reason == TraceReason.TypeMismatch)
            return $"{label}: {actual.Text} cannot be compared with {expected}.";

        if (c.Reason == TraceReason.RelativeDateUnresolvable)
            return $"{label}: {actual.Text}. The rule's window-relative date ({c.WindowRelative}) cannot be worked out, " +
                   "because the checking window has no pupil data start date. So the rule cannot decide.";

        if (c.Reason == TraceReason.CountryNotInLookup)
            return $"{label}: {actual.Text}. This country is not in the country-languages lookup, so the rule cannot decide.";

        if (actual.Kind != TraceValueKind.Known)
        {
            var answer = actual.Kind == TraceValueKind.Uncertain
                ? $"not certain (believed {actual.Text})"
                : "no answer";
            return $"{label}: {answer}. The rule needs a certain answer.";
        }

        var value = actual.Text;
        if (c.Operator == TraceOperator.OfficialLanguageIs)
            return OfficialLanguage(c, label, value, expected);

        if (c.Negated)
            return $"{label}: {value}. The rule needs a value that does not match {Need(c)}.";

        var passed = c.Result == TraceResult.True;
        return c.Operator switch
        {
            TraceOperator.IsKnownAndCertain => $"{label}: {value} (a certain answer).",
            TraceOperator.Eq => passed ? $"{label}: {value}." : $"{label}: {value}. The rule needs {expected}.",
            _ => passed ? $"{label}: {value} ({Need(c)})." : $"{label}: {value}. The rule needs {Need(c)}."
        };
    }

    private static string OfficialLanguage(ConditionTrace c, string label, string? country, string language)
    {
        var official = (c.Negated ? DecisionTrace.Negate(c.Result) : c.Result) == TraceResult.True;
        var fact = $"{label}: {country}. {language} is {(official ? string.Empty : "not ")}an official language there.";
        if (c.Result == TraceResult.True)
            return fact;

        var needs = c.Negated ? "is not" : "is";
        return $"{fact} The rule needs a country where {language} {needs} an official language.";
    }

    // What the rule needs, in words: "on or after 2022-09-01", "one of A, B", "a value other than A".
    private static string Need(ConditionTrace c)
    {
        var expected = c.Expected.Count > 0 ? c.Expected[0] : string.Empty;
        var isDate = DateLiteral().IsMatch(expected);
        return c.Operator switch
        {
            TraceOperator.Eq => expected,
            TraceOperator.Neq => $"a value other than {expected}",
            TraceOperator.In => $"one of {string.Join(", ", c.Expected)}",
            TraceOperator.Lt => (isDate ? "before " : "less than ") + expected,
            TraceOperator.Lte => (isDate ? "on or before " : "at most ") + expected,
            TraceOperator.Gt => (isDate ? "after " : "more than ") + expected,
            TraceOperator.Gte => (isDate ? "on or after " : "at least ") + expected,
            _ => expected
        };
    }

    private static string Word(TraceResult r) => r switch
    {
        TraceResult.True => "true",
        TraceResult.False => "false",
        _ => "not known"
    };

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")]
    private static partial Regex DateLiteral();
}
