using System.Globalization;
using DfE.CheckPerformanceData.Application.RequestSubmission;
using DfE.CheckPerformanceData.Application.RulesEngine;

namespace DfE.CheckPerformanceData.Application.AdminRequests;

/// <summary>
/// Explains a decision in plain English, so that an admin user can answer "why did my request
/// get this outcome?" without a developer (#995). The text names each question by the title the
/// school saw, and each answer by its label. It shows no field names, codes or rule ids.
/// </summary>
/// <remarks>
/// For a request that reached the default rule, the text explains the closest rule that could
/// have approved or rejected it. A rule that only sends requests to Scrutiny is not a candidate.
/// A rule that could not decide comes before a rule that did not apply, because a better answer
/// could change its result. Among equals, the rule with the most parts that passed is closest. A
/// rule that failed on the checking window type is not a candidate: it is for another window.
/// An option of an "any" that another option passed did not decide anything (it is
/// <see cref="ConditionTrace.Overruled"/>), so the text leaves it out.
/// </remarks>
public static class DecisionNarrator
{
    private const string WindowTypeField = "checkingWindowType";

    public static DecisionNarrative Narrate(
        DecisionTrace trace, DecisionStatus outcome, IReadOnlyList<AnswerRecord>? answers)
    {
        var words = new Words(answers);

        if (trace.Branches.Count == 0)
        {
            return Only($"This {Went(outcome)} because the rules engine could not check this request. " +
                        "The technical detail below says why.");
        }

        var matched = trace.Branches[^1].Result == TraceResult.True ? trace.Branches[^1] : null;
        if (matched is not null && !matched.IsDefault)
        {
            var kind = matched.Status switch
            {
                DecisionStatus.AutoApproved => "a rule that approves requests",
                DecisionStatus.AutoRejected => "a rule that rejects requests",
                _ => "a rule that sends requests to Scrutiny"
            };
            var met = Sentences(matched.Conditions.Where(c => c.Result == TraceResult.True), words);
            return new DecisionNarrative(
                $"This {Went(matched.Status ?? outcome)} because it meets {kind}{(met.Count > 0 ? ":" : ".")}",
                null, [], null, met);
        }

        var tried = trace.Branches.Where(b => !b.IsDefault).ToList();
        if (tried.Count == 0)
            return Only($"This {Went(outcome)} because every request of this type goes to Scrutiny.");

        var closest = tried
            .Where(b => b.Status is DecisionStatus.AutoApproved or DecisionStatus.AutoRejected)
            .Where(b => !FailedOnWindowType(b))
            .OrderBy(b => b.Result == TraceResult.Unknown ? 0 : 1)
            .ThenByDescending(b => b.Conditions.Count(c => c.Result == TraceResult.True))
            .FirstOrDefault();
        if (closest is null)
            return Only($"This {Went(outcome)} because no rule for this checking window could approve or reject it.");

        var could = closest.Status == DecisionStatus.AutoRejected ? "rejected" : "approved";
        var passed = Sentences(closest.Conditions.Where(c => c.Result == TraceResult.True), words);
        return new DecisionNarrative(
            $"This {Went(outcome)} because no rule could approve or reject it.",
            $"The closest rule could have {could} it. It did not apply because:",
            Sentences(closest.Conditions.Where(c => c.Result != TraceResult.True), words),
            passed.Count > 0 ? "These parts of the rule passed:" : null,
            passed);
    }

    private static DecisionNarrative Only(string headline) => new(headline, null, [], null, []);

    private static string Went(DecisionStatus status) => status switch
    {
        DecisionStatus.AutoApproved => "was auto approved",
        DecisionStatus.AutoRejected => "was auto rejected",
        _ => "went to Scrutiny"
    };

    private static bool FailedOnWindowType(BranchTrace branch) =>
        branch.Conditions.Any(c => c.Field == WindowTypeField && c.Result == TraceResult.False && !c.Overruled);

    private static IReadOnlyList<string> Sentences(IEnumerable<ConditionTrace> conditions, Words words) =>
        conditions
            .Where(c => !c.Overruled)
            .Where(c => c.Operator is not (TraceOperator.Not or TraceOperator.Otherwise))
            .Select(words.Sentence)
            .ToList();

    // Builds the sentence for one condition.
    private sealed class Words(IReadOnlyList<AnswerRecord>? answers)
    {
        private readonly Dictionary<string, AnswerRecord> _answers =
            (answers ?? []).GroupBy(a => a.QuestionId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        public string Sentence(ConditionTrace c)
        {
            if (c.Operator == TraceOperator.OfficialLanguageIs)
                return Language(c);

            if (c.Field is not null && AnswerFieldMap.IsOptionFanOutField(c.Field))
                return Option(c);

            var answer = AnswerFor(c.Field);
            var subject = answer is not null
                ? $"The answer to “{answer.QuestionTitle}”"
                : Capitalise(FieldPhrases.For(c.Field));
            var actual = c.Actual ?? TraceValue.Missing;

            if (c.Reason == TraceReason.RelativeDateUnresolvable)
                return $"{subject} could not be checked, because the rule's date cannot be worked out for this checking window.";

            if (c.Operator == TraceOperator.IsKnownAndCertain)
            {
                return c.Result == TraceResult.True
                    ? $"{subject} was {Shown(c, actual, answer)}."
                    : $"{subject} was {Missing(c, actual, answer)}. The rule needs a certain answer.";
            }

            var need = Need(c);
            if (c.Reason == TraceReason.TypeMismatch)
                return $"{subject} was {Shown(c, actual, answer)}. The rule cannot compare it with {need}.";

            if (actual.Kind == TraceValueKind.Uncertain)
            {
                return answer is not null
                    ? $"{subject} was “{answer.Value}”. The rule needs a certain answer of {need}."
                    : $"{subject} was not certain (believed {Plain(c.Field, actual.Text)}). The rule needs a certain answer of {need}.";
            }

            if (actual.Kind == TraceValueKind.Missing)
            {
                return answer is not null && !string.IsNullOrWhiteSpace(answer.Value)
                    ? $"{subject} was “{answer.Value}”. The rule needs {need}."
                    : $"{subject} was not given. The rule needs {need}.";
            }

            var shown = Shown(c, actual, answer);
            if (c.Result == TraceResult.True)
            {
                return c.Operator is TraceOperator.Eq && !c.Negated
                    ? $"{subject} was {shown}."
                    : $"{subject} was {shown}. This is {need}.";
            }
            return $"{subject} was {shown}. The rule needs {need}.";
        }

        // A field that one option of a shared question sets. The question's answer label is not
        // the field's value, so the sentence says if the answer included the option.
        private string Option(ConditionTrace c)
        {
            var answer = AnswerFor(c.Field);
            var subject = answer is not null ? $"The answer to “{answer.QuestionTitle}”" : "The answer";
            var option = $"“{FieldLabels.For(c.Field)}”";
            var actual = c.Actual ?? TraceValue.Missing;
            var needsIncluded = c.Expected.Count > 0
                && ((c.Expected[0] == "true") != c.Negated) != (c.Operator == TraceOperator.Neq);
            var need = needsIncluded ? "an answer that includes it" : "an answer that does not include it";

            if (actual.Kind != TraceValueKind.Known || actual.Text is not ("true" or "false"))
                return $"{subject} was not given, so the rule cannot tell if it included {option}. The rule needs {need}.";

            var included = actual.Text == "true";
            var fact = $"{subject} {(included ? "included" : "did not include")} {option}.";
            return c.Result == TraceResult.True || c.Operator is not (TraceOperator.Eq or TraceOperator.Neq)
                ? fact
                : $"{fact} The rule needs {need}.";
        }

        // officialLanguageIs, usually inside a not. The country comes from the answer label when
        // the request document has one, so the admin sees "Spain", not "ES".
        private string Language(ConditionTrace c)
        {
            var language = c.Expected.Count > 0 ? c.Expected[0] : "English";
            var answer = AnswerFor(c.Field);
            var actual = c.Actual ?? TraceValue.Missing;
            var country = !string.IsNullOrWhiteSpace(answer?.Value) ? answer!.Value! : Unquote(actual.Text) ?? "the country";

            if (c.Reason == TraceReason.CountryNotInLookup)
                return $"{country} is not in the country language list, so the rule cannot tell if {language} is an official language there.";

            if (actual.Kind != TraceValueKind.Known)
                return $"The country the pupil came from was not given, so the rule cannot tell if {language} is an official language there.";

            // The result before any not: does the country have the language?
            var has = (c.Negated ? DecisionTrace.Negate(c.Result) : c.Result) == TraceResult.True;
            var fact = has
                ? $"{country} has {language} as an official language."
                : $"{country} does not have {language} as an official language.";
            if (c.Result == TraceResult.True)
                return fact;
            return c.Negated
                ? $"{fact} The rule needs a country where it is not."
                : $"{fact} The rule needs a country where it is.";
        }

        private AnswerRecord? AnswerFor(string? field)
        {
            if (field is null) return null;
            foreach (var question in AnswerFieldMap.QuestionIdsFor(field))
            {
                if (_answers.TryGetValue(question, out var answer))
                    return answer;
            }
            return null;
        }

        // The value as the admin should read it. An answer label is in quotes, so it matches
        // what the school chose. A date, and a value with no answer behind it, is plain text.
        private static string Shown(ConditionTrace c, TraceValue actual, AnswerRecord? answer) =>
            IsDate(actual.Text) || answer is null || string.IsNullOrWhiteSpace(answer.Value)
                ? Plain(c.Field, actual.Text)
                : $"“{answer.Value}”";

        private static string Missing(ConditionTrace c, TraceValue actual, AnswerRecord? answer) =>
            answer is not null && !string.IsNullOrWhiteSpace(answer.Value)
                ? $"“{answer.Value}”"
                : actual.Kind == TraceValueKind.Uncertain
                    ? $"not certain (believed {Plain(c.Field, actual.Text)})"
                    : "not given";

        private static string Need(ConditionTrace c)
        {
            var values = c.Expected.Select(e => Quoted(c.Field, e)).ToList();
            var first = values.Count > 0 ? values[0] : string.Empty;
            var isDate = c.Expected.Count > 0 && IsDate(c.Expected[0]);
            var need = c.Operator switch
            {
                TraceOperator.Eq => first,
                TraceOperator.Neq => $"anything other than {first}",
                TraceOperator.In => values.Count == 1 ? first : $"one of {string.Join(", ", values[..^1])} or {values[^1]}",
                TraceOperator.Lt => (isDate ? "a date before " : "less than ") + first,
                TraceOperator.Lte => (isDate ? "a date on or before " : "at most ") + first,
                TraceOperator.Gt => (isDate ? "a date after " : "more than ") + first,
                TraceOperator.Gte => (isDate ? "a date on or after " : "at least ") + first,
                _ => first
            };
            if (c.Result == TraceResult.True && isDate)
                need = need.Replace("a date ", string.Empty, StringComparison.Ordinal);
            return c.Negated ? $"anything but {need}" : need;
        }

        // A rule value in quotes, unless it is a date or a number.
        private static string Quoted(string? field, string raw)
        {
            var plain = Plain(field, raw);
            return IsDate(raw) || plain.All(ch => char.IsDigit(ch)) ? plain : $"“{plain}”";
        }

        private static string Plain(string? field, string? raw)
        {
            var text = Unquote(raw) ?? string.Empty;
            if (IsDate(text))
                return DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture)
                    .ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
            if (text is "true") return "Yes";
            if (text is "false") return "No";
            return FieldPhrases.Value(field, text);
        }

        private static string? Unquote(string? text) =>
            text is { Length: >= 2 } && text[0] == '"' && text[^1] == '"' ? text[1..^1] : text;

        private static bool IsDate(string? text) =>
            DateOnly.TryParseExact(Unquote(text), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

        private static string Capitalise(string text) =>
            text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
    }
}
