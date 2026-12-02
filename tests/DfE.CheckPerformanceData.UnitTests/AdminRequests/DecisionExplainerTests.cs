using DfE.CheckPerformanceData.Application.AdminRequests;
using DfE.CheckPerformanceData.Application.RulesEngine;
using RulesEngineImpl = DfE.CheckPerformanceData.Application.RulesEngine.RulesEngine;

namespace DfE.CheckPerformanceData.Application.UnitTests.AdminRequests;

// #882: the admin request details page explains a decision in plain words. These tests run
// the real engine, so the explanation is tested against the trace the engine writes.
public sealed class DecisionExplainerTests
{
    private static readonly Lookups Languages = new(
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["SE"] = ["Swedish"],
            ["IE"] = ["English", "Irish"],
        });

    [Fact]
    public void AnUncertainAnswer_GivesCouldNotDecide_AndTheDefaultRuleDecides()
    {
        var explanation = Explain(Eal(), Ctx(
            ("firstLanguage", new FieldValue.Uncertain(new FieldValue.Str("ENG"))),
            ("countryOfOrigin", new FieldValue.Str("SE")),
            ("schoolAdmissionDate", new FieldValue.Date(new DateOnly(2023, 1, 5)))));

        Assert.Equal(
            "No other rule applied, so the default rule EAL-DEF decided the outcome. " +
            "1 rule could not decide, because an answer is missing or not certain.",
            explanation.Summary);
        var rule = explanation.Rules[0];
        Assert.Equal(RuleVerdict.CouldNotDecide, rule.Verdict);
        Assert.Equal(
            ["First language: not certain (believed \"ENG\"). The rule needs a certain answer."],
            rule.Reasons);
        Assert.Equal(RuleVerdict.Applied, explanation.Rules[^1].Verdict);
        Assert.Equal(
            ["This is the default rule. It applies when no earlier rule applies."],
            explanation.Rules[^1].Reasons);
    }

    [Fact]
    public void AFailedRule_ShowsOnlyTheConditionThatStoppedIt()
    {
        var explanation = Explain(Eal(), Ctx(("firstLanguage", new FieldValue.Str("ENG"))));

        var rule = explanation.Rules[0];
        Assert.Equal(RuleVerdict.DidNotApply, rule.Verdict);
        Assert.Equal(["First language: \"ENG\". The rule needs \"OTH\"."], rule.Reasons);
    }

    [Fact]
    public void TheMatchedRule_ShowsEachConditionItMet()
    {
        var explanation = Explain(Eal(), Ctx(
            ("firstLanguage", new FieldValue.Str("OTH")),
            ("countryOfOrigin", new FieldValue.Str("SE")),
            ("schoolAdmissionDate", new FieldValue.Date(new DateOnly(2023, 1, 5)))));

        Assert.Equal("Rule EAL-ACC decided the outcome, because it met its conditions.", explanation.Summary);
        Assert.Equal(
        [
            "First language: \"OTH\".",
            "Country the pupil came from: \"SE\". English is not an official language there.",
            "Date the pupil started at this school: 2023-01-05 (on or after 2022-09-01).",
        ], explanation.Rules[0].Reasons);
    }

    [Fact]
    public void AFailedNot_SaysWhatTheRuleNeeds()
    {
        var explanation = Explain(Eal(), Ctx(
            ("firstLanguage", new FieldValue.Str("OTH")),
            ("countryOfOrigin", new FieldValue.Str("IE"))));

        Assert.Equal(
            ["Country the pupil came from: \"IE\". English is an official language there. " +
             "The rule needs a country where English is not an official language."],
            explanation.Rules[0].Reasons);
    }

    [Fact]
    public void EachMissingAnswer_IsAReason()
    {
        var explanation = Explain(Eal(), Ctx());

        Assert.Equal(
        [
            "First language: no answer. The rule needs a certain answer.",
            "Country the pupil came from: no answer. The rule needs a certain answer.",
            "Date the pupil started at this school: no answer. The rule needs a certain answer.",
        ], explanation.Rules[0].Reasons);
    }

    [Fact]
    public void ACountryNotInTheLookup_SaysTheRuleCannotDecide()
    {
        var explanation = Explain(Eal(), Ctx(
            ("firstLanguage", new FieldValue.Str("OTH")),
            ("countryOfOrigin", new FieldValue.Str("ZZ")),
            ("schoolAdmissionDate", new FieldValue.Date(new DateOnly(2023, 1, 5)))));

        Assert.Equal(
            ["Country the pupil came from: \"ZZ\". This country is not in the country-languages lookup, so the rule cannot decide."],
            explanation.Rules[0].Reasons);
    }

    [Fact]
    public void AWindowRelativeDateWithNoWindowDate_SaysTheRuleCannotDecide()
    {
        var rules = new RuleSet("test", DateTimeOffset.UtcNow,
        [
            new OutcomeRules("X", "X",
            [
                new RuleBranch("R1", DecisionStatus.AutoApproved, new Predicate.FieldCompare("schoolAdmissionDate",
                    CompareOp.Lt, new FieldValue.RelativeDate(new RelativeDateSpec.FirstSeptemberMinusYears(3)))),
                new RuleBranch("DEF", DecisionStatus.Scrutiny, Predicate.Otherwise.Instance),
            ]),
        ]);

        var explanation = Explain(rules, Ctx(("schoolAdmissionDate", new FieldValue.Date(new DateOnly(2021, 9, 1)))));

        Assert.Equal(
            ["Date the pupil started at this school: 2021-09-01. The rule's window-relative date (firstSeptemberMinusYears) " +
             "cannot be worked out, because the checking window has no pupil data start date. So the rule cannot decide."],
            explanation.Rules[0].Reasons);
    }

    [Fact]
    public void AnOptionThatWasNotNeeded_IsNotAReason()
    {
        var rules = new RuleSet("test", DateTimeOffset.UtcNow,
        [
            new OutcomeRules("X", "X",
            [
                new RuleBranch("R1", DecisionStatus.AutoApproved, new Predicate.AllOf(
                [
                    new Predicate.AnyOf(
                    [
                        new Predicate.FieldEq("firstLanguage", new FieldValue.Str("ENG")),
                        new Predicate.FieldEq("firstLanguage", new FieldValue.Str("OTH")),
                    ]),
                    new Predicate.FieldEq("countryOfOrigin", new FieldValue.Str("SE")),
                ])),
                new RuleBranch("DEF", DecisionStatus.Scrutiny, Predicate.Otherwise.Instance),
            ]),
        ]);

        var explanation = Explain(rules, Ctx(
            ("firstLanguage", new FieldValue.Str("OTH")),
            ("countryOfOrigin", new FieldValue.Str("IE"))));

        Assert.Equal(["Country the pupil came from: \"IE\". The rule needs \"SE\"."], explanation.Rules[0].Reasons);
    }

    [Fact]
    public void ATraceCutShort_StillKnowsTheDefaultRule()
    {
        var trace = new DecisionTrace(
            [new BranchTrace("DEF", TraceResult.True, [], DecisionStatus.Scrutiny, IsDefault: true)], Truncated: true);

        Assert.Equal(
            "No other rule applied, so the default rule DEF decided the outcome.",
            DecisionExplainer.Explain(trace).Summary);
    }

    [Fact]
    public void ASyntheticDecision_GivesItsNote()
    {
        var explanation = DecisionExplainer.Explain(DecisionTrace.FromNote("Could not parse 'not-a-date'."));

        Assert.Empty(explanation.Rules);
        Assert.Equal("The rules engine did not try any rule. Could not parse 'not-a-date'.", explanation.Summary);
    }

    [Fact]
    public void TheFullTrace_IsTheTraceLines()
    {
        var trace = new RulesEngineImpl().Evaluate(Eal(), Ctx(), Languages).Trace;

        Assert.Equal(trace.ToLines(), DecisionExplainer.Explain(trace).TraceLines);
    }

    [Fact]
    public void EachCatalogueField_HasPlainWords()
    {
        var missing = FieldCatalogue.All.Keys.Where(f => !FieldLabels.All.ContainsKey(f)).ToList();

        Assert.Empty(missing);
    }

    private static DecisionExplanation Explain(RuleSet rules, RuleContext ctx) =>
        DecisionExplainer.Explain(new RulesEngineImpl().Evaluate(rules, ctx, Languages).Trace);

    private static RuleSet Eal() =>
        new("test", DateTimeOffset.UtcNow,
        [
            new OutcomeRules("X", "X",
            [
                new RuleBranch("EAL-ACC", DecisionStatus.AutoApproved, new Predicate.AllOf(
                [
                    new Predicate.FieldEq("firstLanguage", new FieldValue.Str("OTH")),
                    new Predicate.Not(new Predicate.OfficialLanguageIs("countryOfOrigin", "English")),
                    new Predicate.FieldCompare("schoolAdmissionDate", CompareOp.Gte,
                        new FieldValue.Date(new DateOnly(2022, 9, 1))),
                ])),
                new RuleBranch("EAL-DEF", DecisionStatus.Scrutiny, Predicate.Otherwise.Instance),
            ]),
        ]);

    private static RuleContext Ctx(params (string Field, FieldValue Value)[] fields)
    {
        var all = new Dictionary<string, FieldValue>(StringComparer.Ordinal)
        {
            ["requestType"] = new FieldValue.Str("X"),
        };
        foreach (var (field, value) in fields)
            all[field] = value;
        return new RuleContext("X", "KS4June", all);
    }
}
