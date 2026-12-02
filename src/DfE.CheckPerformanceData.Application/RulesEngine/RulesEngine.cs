using System.Globalization;

namespace DfE.CheckPerformanceData.Application.RulesEngine;

/// <summary>
/// Pure evaluator. Walks a validated <see cref="RuleSet"/> against a
/// <see cref="RuleContext"/> and emits a <see cref="Decision"/> with a structured
/// <see cref="DecisionTrace"/>. Never throws on well-formed (validated) input.
/// </summary>
public sealed class RulesEngine : IRulesEngine
{
    // The most conditions one trace records. A rule set never comes near it; it stops a
    // runaway rule from making a trace too large to store.
    internal const int MaxTraceConditions = 200;

    // The longest value a condition records. A free-text answer reaches the rule context
    // intact, so without this limit one value could be any length.
    internal const int MaxValueLength = 200;

    public Decision Evaluate(RuleSet rules, RuleContext ctx, Lookups lookups)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(lookups);

        var outcome = rules.Outcomes.FirstOrDefault(o => string.Equals(o.Key, ctx.OutcomeKey, StringComparison.Ordinal));
        if (outcome is null)
        {
            return Decision.UnmatchedOutcome(ctx.OutcomeKey);
        }

        // One trace for the whole outcome (#882). It records each rule the engine tries, with
        // its conditions. A fall-through to "otherwise" then shows why each earlier rule did
        // not match.
        var trace = new TraceBuilder();
        foreach (var branch in outcome.Rules)
        {
            var conditions = trace.StartBranch();
            var result = Eval(branch.When, ctx, lookups, trace);
            trace.EndBranch(branch.Id, branch.Status, branch.When is Predicate.Otherwise, result, conditions);
            if (result == TraceResult.True)
            {
                return new Decision(branch.Status, outcome.Key, branch.Id, trace.Build());
            }
            // result is False or Unknown -> branch does not match; try the next.
        }

        // The validator guarantees a terminal "otherwise" exists, so reaching here means
        // the ruleset bypassed validation. Default to Scrutiny per the safety policy.
        return Decision.NoMatch(outcome.Key, trace.Build());
    }

    // --- three-valued evaluation ---

    private static TraceResult Eval(Predicate predicate, RuleContext ctx, Lookups lookups, TraceBuilder trace)
    {
        switch (predicate)
        {
            // Recorded so that the matched "otherwise" rule has a condition to show.
            case Predicate.Otherwise:
                trace.Add(new ConditionTrace(TraceOperator.Otherwise, null, [], null, TraceResult.True));
                return TraceResult.True;

            case Predicate.AllOf all:
            {
                var anyUnknown = false;
                foreach (var item in all.Items)
                {
                    var r = Eval(item, ctx, lookups, trace);
                    if (r == TraceResult.False) return TraceResult.False;
                    if (r == TraceResult.Unknown) anyUnknown = true;
                }
                return anyUnknown ? TraceResult.Unknown : TraceResult.True;
            }

            case Predicate.AnyOf any:
            {
                var anyUnknown = false;
                var start = trace.Position;
                foreach (var item in any.Items)
                {
                    var itemStart = trace.Position;
                    var r = Eval(item, ctx, lookups, trace);
                    if (r == TraceResult.True)
                    {
                        // The earlier options did not decide the any. Mark them, so that an
                        // explanation does not give them as a reason.
                        trace.MarkOverruled(start, itemStart);
                        return TraceResult.True;
                    }
                    if (r == TraceResult.Unknown) anyUnknown = true;
                }
                return anyUnknown ? TraceResult.Unknown : TraceResult.False;
            }

            case Predicate.Not not:
            {
                var before = trace.Position;
                var r = Eval(not.Inner, ctx, lookups, trace);
                var negated = DecisionTrace.Negate(r);
                // A not around one condition marks that condition, so it reads as one line of
                // reason. A not around a group gets its own entry after the group.
                if (!trace.NegateLastIfSingle(before, negated))
                {
                    trace.Add(new ConditionTrace(TraceOperator.Not, null, [], null, negated));
                }
                return negated;
            }

            case Predicate.FieldEq eq:       return LeafEq(TraceOperator.Eq, eq.Field, eq.Value, ctx, trace);
            case Predicate.FieldNeq neq:     return LeafEq(TraceOperator.Neq, neq.Field, neq.Value, ctx, trace);
            case Predicate.FieldIn inP:      return LeafIn(inP.Field, inP.Values, ctx, trace);
            case Predicate.FieldCompare cmp: return LeafCompare(cmp.Field, cmp.Op, cmp.Value, ctx, trace);
            case Predicate.IsKnownAndCertain iknown: return LeafIsKnown(iknown.Field, ctx, trace);
            case Predicate.OfficialLanguageIs lang: return LeafOfficialLanguage(lang, ctx, lookups, trace);

            default: throw new InvalidOperationException($"Unhandled predicate {predicate.GetType().Name}.");
        }
    }

    // --- leaf evaluations (each records one condition) ---

    // Eq and Neq. A relative date literal resolves first (#800); one with no date in this
    // window makes the condition unknown, so the branch cannot match (fail closed).
    private static TraceResult LeafEq(TraceOperator op, string field, FieldValue value, RuleContext ctx, TraceBuilder trace)
    {
        var actual = ctx.GetField(field);
        var literal = ResolveLiteral(value, ctx.PupilDataStartDate);
        var relative = RelativeForm(value);
        if (literal is null)
        {
            trace.Add(new ConditionTrace(op, field, [], Value(actual), TraceResult.Unknown,
                WindowRelative: relative, Reason: TraceReason.RelativeDateUnresolvable));
            return TraceResult.Unknown;
        }

        var equal = Equal(actual, literal);
        var result = actual.IsKnownAndCertain ? Tri(op == TraceOperator.Eq ? equal : !equal) : TraceResult.Unknown;
        trace.Add(new ConditionTrace(op, field, [Render(literal)], Value(actual), result, WindowRelative: relative));
        return result;
    }

    private static TraceResult LeafIn(string field, IReadOnlyList<FieldValue> values, RuleContext ctx, TraceBuilder trace)
    {
        var actual = ctx.GetField(field);
        var resolved = new List<FieldValue>(values.Count);
        foreach (var v in values)
        {
            if (ResolveLiteral(v, ctx.PupilDataStartDate) is not { } r)
            {
                trace.Add(new ConditionTrace(TraceOperator.In, field, [], Value(actual), TraceResult.Unknown,
                    WindowRelative: RelativeForm(v), Reason: TraceReason.RelativeDateUnresolvable));
                return TraceResult.Unknown;
            }
            resolved.Add(r);
        }

        var result = actual.IsKnownAndCertain ? Tri(resolved.Any(v => Equal(actual, v))) : TraceResult.Unknown;
        trace.Add(new ConditionTrace(TraceOperator.In, field, resolved.Select(Render).ToList(), Value(actual), result));
        return result;
    }

    private static TraceResult LeafCompare(string field, CompareOp op, FieldValue value, RuleContext ctx, TraceBuilder trace)
    {
        var actual = ctx.GetField(field);
        var traceOp = op switch
        {
            CompareOp.Lt => TraceOperator.Lt,
            CompareOp.Lte => TraceOperator.Lte,
            CompareOp.Gt => TraceOperator.Gt,
            _ => TraceOperator.Gte,
        };
        var relative = RelativeForm(value);

        if (ResolveLiteral(value, ctx.PupilDataStartDate) is not { } literal)
        {
            trace.Add(new ConditionTrace(traceOp, field, [], Value(actual), TraceResult.Unknown,
                WindowRelative: relative, Reason: TraceReason.RelativeDateUnresolvable));
            return TraceResult.Unknown;
        }

        IReadOnlyList<string> expected = [Render(literal)];
        if (!actual.IsKnownAndCertain)
        {
            trace.Add(new ConditionTrace(traceOp, field, expected, Value(actual), TraceResult.Unknown, WindowRelative: relative));
            return TraceResult.Unknown;
        }

        int cmp;
        switch (actual)
        {
            case FieldValue.Num an when literal is FieldValue.Num bn:
                cmp = decimal.Compare(an.Value, bn.Value);
                break;
            case FieldValue.Date ad when literal is FieldValue.Date bd:
                cmp = ad.Value.CompareTo(bd.Value);
                break;
            default:
                trace.Add(new ConditionTrace(traceOp, field, expected, Value(actual), TraceResult.Unknown,
                    WindowRelative: relative, Reason: TraceReason.TypeMismatch));
                return TraceResult.Unknown;
        }

        var pass = op switch
        {
            CompareOp.Lt  => cmp < 0,
            CompareOp.Lte => cmp <= 0,
            CompareOp.Gt  => cmp > 0,
            CompareOp.Gte => cmp >= 0,
            _ => false,
        };
        trace.Add(new ConditionTrace(traceOp, field, expected, Value(actual), Tri(pass), WindowRelative: relative));
        return Tri(pass);
    }

    private static TraceResult LeafIsKnown(string field, RuleContext ctx, TraceBuilder trace)
    {
        var actual = ctx.GetField(field);
        var result = Tri(actual.IsKnownAndCertain);
        trace.Add(new ConditionTrace(TraceOperator.IsKnownAndCertain, field, [], Value(actual), result));
        return result;
    }

    private static TraceResult LeafOfficialLanguage(Predicate.OfficialLanguageIs lang, RuleContext ctx, Lookups lookups, TraceBuilder trace)
    {
        var actual = ctx.GetField(lang.CountryField);
        if (actual is not FieldValue.Str s || !actual.IsKnownAndCertain)
        {
            trace.Add(new ConditionTrace(TraceOperator.OfficialLanguageIs, lang.CountryField, [lang.Language],
                Value(actual), TraceResult.Unknown));
            return TraceResult.Unknown;
        }

        // Fail closed (#994): a code that is not in the map is unknown, not "no official language".
        // Otherwise a `not officialLanguageIs` rule auto approves each country that the map lacks.
        if (!lookups.IsKnownCountry(s.Value))
        {
            trace.Add(new ConditionTrace(TraceOperator.OfficialLanguageIs, lang.CountryField, [lang.Language],
                Value(actual), TraceResult.Unknown, Reason: TraceReason.CountryNotInLookup));
            return TraceResult.Unknown;
        }

        var result = Tri(lookups.CountryHasOfficialLanguage(s.Value, lang.Language));
        trace.Add(new ConditionTrace(TraceOperator.OfficialLanguageIs, lang.CountryField, [lang.Language],
            Value(actual), result));
        return result;
    }

    // --- helpers ---

    private static TraceResult Tri(bool b) => b ? TraceResult.True : TraceResult.False;

    private static bool Equal(FieldValue a, FieldValue b) => (a, b) switch
    {
        (FieldValue.Str sa,  FieldValue.Str sb)  => string.Equals(sa.Value, sb.Value, StringComparison.Ordinal),
        (FieldValue.Bool ba, FieldValue.Bool bb) => ba.Value == bb.Value,
        (FieldValue.Num na,  FieldValue.Num nb)  => na.Value == nb.Value,
        (FieldValue.Date da, FieldValue.Date db) => da.Value == db.Value,
        _ => false,
    };

    /// <summary>
    /// Resolves a rule literal before a leaf compares it (#800). A relative
    /// date resolves against the window's PupilData exercise start date;
    /// null means the form has no date in this window and the leaf must not
    /// decide. Any other literal passes through unchanged.
    /// </summary>
    private static FieldValue? ResolveLiteral(FieldValue value, DateOnly? pupilDataStartDate) => value switch
    {
        FieldValue.RelativeDate rd
            when RelativeDateResolver.TryResolve(rd.Spec, pupilDataStartDate, out var date)
            => new FieldValue.Date(date),
        FieldValue.RelativeDate => null,
        _ => value,
    };

    // The window-relative form name of a literal, so the trace shows that a date came from the
    // window, not from a fixed date (#800). Null for any other literal.
    private static string? RelativeForm(FieldValue value) =>
        value is FieldValue.RelativeDate rd ? rd.Spec.WindowRelative : null;

    private static TraceValue Value(FieldValue v) => v switch
    {
        FieldValue.Unknown => TraceValue.Missing,
        FieldValue.Uncertain u => new TraceValue(TraceValueKind.Uncertain, Render(u.Inner)),
        _ => new TraceValue(TraceValueKind.Known, Render(v)),
    };

    // Only a string can be long. It is shortened inside its quotes, so the closing quote stays
    // and the admin page can remove both quotes.
    private static string Render(FieldValue v) =>
        v switch
        {
            FieldValue.Str s        => $"\"{Shorten(s.Value)}\"",
            FieldValue.Bool b       => b.Value ? "true" : "false",
            FieldValue.Num n        => n.Value.ToString(CultureInfo.InvariantCulture),
            FieldValue.Date d       => d.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            FieldValue.Unknown      => "unknown",
            FieldValue.Uncertain u  => $"uncertain({Render(u.Inner)})",
            FieldValue.RelativeDate rd => $"window-relative: {rd.Spec.WindowRelative}",
            _ => "?",
        };

    private static string Shorten(string value) =>
        value.Length <= MaxValueLength ? value : string.Concat(value.AsSpan(0, MaxValueLength), "…");

    // Collects the trace while the engine evaluates. It stops recording conditions at
    // MaxTraceConditions and marks the trace as truncated.
    private sealed class TraceBuilder
    {
        private readonly List<BranchTrace> _branches = [];
        private List<ConditionTrace> _current = [];
        private int _count;
        private bool _truncated;

        public int Position => _current.Count;

        public List<ConditionTrace> StartBranch() => _current = [];

        public void EndBranch(
            string ruleId, DecisionStatus status, bool isDefault, TraceResult result, List<ConditionTrace> conditions) =>
            _branches.Add(new BranchTrace(ruleId, result, conditions, status, isDefault));

        public void Add(ConditionTrace condition)
        {
            if (_count >= MaxTraceConditions)
            {
                _truncated = true;
                return;
            }
            _count++;
            _current.Add(condition);
        }

        // Marks the conditions recorded at positions [from, to) as overruled.
        public void MarkOverruled(int from, int to)
        {
            for (var i = from; i < Math.Min(to, _current.Count); i++)
                _current[i] = _current[i] with { Overruled = true };
        }

        // Marks the one condition added since `before` as negated. Returns false when the not
        // wrapped more or less than one recorded condition.
        public bool NegateLastIfSingle(int before, TraceResult negated)
        {
            if (_current.Count != before + 1)
                return false;
            var last = _current[^1];
            if (last.Operator is TraceOperator.Not or TraceOperator.Otherwise || last.Negated)
                return false;
            _current[^1] = last with { Negated = true, Result = negated };
            return true;
        }

        public DecisionTrace Build() => new(_branches, Truncated: _truncated);
    }
}
