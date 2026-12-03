using DfE.CheckPerformanceData.Application.AdminRequests;
using DfE.CheckPerformanceData.Application.RequestSubmission;
using DfE.CheckPerformanceData.Application.RulesEngine;
using RulesEngineImpl = DfE.CheckPerformanceData.Application.RulesEngine.RulesEngine;

namespace DfE.CheckPerformanceData.Application.UnitTests.AdminRequests;

// #995: the admin request details page says, in plain English, why a request got its outcome.
// These tests run the real engine over a small rule set, so the text is tested against the
// trace that the engine writes. The rules are built here, not read from the seed.
public sealed class DecisionNarratorTests
{
    private static readonly Lookups Languages = new(
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["ES"] = ["Spanish"],
            ["IE"] = ["English", "Irish"],
        });

    private static readonly AnswerRecord FirstLanguageNotKnown =
        Answer("first-language", "What is the pupil's first language?", "Not known");

    private static readonly AnswerRecord FirstLanguageOther =
        Answer("first-language", "What is the pupil's first language?", "Other than English");

    private static readonly AnswerRecord FirstLanguageEnglish =
        Answer("first-language", "What is the pupil's first language?", "English");

    private static readonly AnswerRecord CountrySpain =
        Answer("country-originally-from", "Which country is the pupil originally from?", "Spain");

    private static readonly AnswerRecord CountrySamoa =
        Answer("country-originally-from", "Which country is the pupil originally from?", "Samoa");

    private static readonly AnswerRecord StartedOn =
        Answer("date-pupil-started", "When did the pupil start at your school?", "10/05/2026");

    [Fact]
    public void ScrutinyByDefault_ExplainsTheClosestRule_WithTheAnswerTheSchoolGave()
    {
        var narrative = Narrate(
            Ctx(("firstLanguage", FieldValue.Unknown.Instance),
                ("countryOfOrigin", new FieldValue.Str("ES")),
                ("schoolAdmissionDate", new FieldValue.Date(new DateOnly(2026, 5, 10)))),
            [FirstLanguageNotKnown, CountrySpain, StartedOn]);

        Assert.Equal("This went to Scrutiny because no rule could approve or reject it.", narrative.Headline);
        Assert.Equal("The closest rule could have approved it. It did not apply because:", narrative.ReasonsIntro);
        Assert.Equal(
            ["The answer to “What is the pupil's first language?” was “Not known”. The rule needs “Other than English”."],
            narrative.Reasons);
        Assert.Equal("These parts of the rule passed:", narrative.PassedIntro);
        Assert.Equal(
        [
            "The checking window type was KS2.",
            "Spain does not have English as an official language.",
            "The answer to “When did the pupil start at your school?” was 10 May 2026. This is on or after 1 September 2023.",
        ], narrative.Passed);
    }

    [Fact]
    public void AutoApproved_ListsEachPartOfTheRuleThatItMet()
    {
        var narrative = Narrate(
            Ctx(("firstLanguage", new FieldValue.Str("OTH")),
                ("countryOfOrigin", new FieldValue.Str("ES")),
                ("schoolAdmissionDate", new FieldValue.Date(new DateOnly(2026, 5, 10)))),
            [FirstLanguageOther, CountrySpain, StartedOn]);

        Assert.Equal("This was auto approved because it meets a rule that approves requests:", narrative.Headline);
        Assert.Null(narrative.ReasonsIntro);
        Assert.Empty(narrative.Reasons);
        Assert.Contains(
            "The answer to “What is the pupil's first language?” was “Other than English”.",
            narrative.Passed);
        Assert.Contains("Spain does not have English as an official language.", narrative.Passed);
    }

    [Fact]
    public void AutoRejected_ListsThePartsOfTheRuleThatItMet()
    {
        var narrative = Narrate(Ctx(("firstLanguage", new FieldValue.Str("ENG"))), [FirstLanguageEnglish]);

        Assert.Equal("This was auto rejected because it meets a rule that rejects requests:", narrative.Headline);
        Assert.Equal(
            ["The answer to “What is the pupil's first language?” was “English”."],
            narrative.Passed);
    }

    [Fact]
    public void ACountryThatIsNotInTheList_SaysSo()
    {
        var narrative = Narrate(
            Ctx(("firstLanguage", new FieldValue.Str("OTH")),
                ("countryOfOrigin", new FieldValue.Str("WS")),
                ("schoolAdmissionDate", new FieldValue.Date(new DateOnly(2026, 5, 10)))),
            [FirstLanguageOther, CountrySamoa, StartedOn]);

        Assert.Equal("This went to Scrutiny because no rule could approve or reject it.", narrative.Headline);
        Assert.Equal(
            ["Samoa is not in the country language list, so the rule cannot tell if English is an official language there."],
            narrative.Reasons);
    }

    [Fact]
    public void ACountryWithEnglish_StopsTheApproveRule()
    {
        var narrative = Narrate(
            Ctx(("firstLanguage", new FieldValue.Str("OTH")),
                ("countryOfOrigin", new FieldValue.Str("IE")),
                ("schoolAdmissionDate", new FieldValue.Date(new DateOnly(2026, 5, 10)))),
            [FirstLanguageOther, Answer("country-originally-from", "Which country?", "Ireland")]);

        Assert.Equal(
            ["Ireland has English as an official language. The rule needs a country where it is not."],
            narrative.Reasons);
    }

    [Fact]
    public void ADateBeforeTheCutoff_SaysWhatTheRuleNeeds()
    {
        var narrative = Narrate(EarlyStarter(), [FirstLanguageOther, CountrySpain, StartedOn]);

        Assert.Equal(
            ["The answer to “When did the pupil start at your school?” was 31 August 2023. The rule needs a date on or after 1 September 2023."],
            narrative.Reasons);
    }

    [Fact]
    public void AFieldWithNoAnswer_UsesAPlainPhrase()
    {
        var narrative = Narrate(EarlyStarter(), [FirstLanguageOther, CountrySpain]);

        Assert.Equal(
            ["The date the pupil started at this school was 31 August 2023. The rule needs a date on or after 1 September 2023."],
            narrative.Reasons);
    }

    private static RuleContext EarlyStarter() =>
        Ctx(("firstLanguage", new FieldValue.Str("OTH")),
            ("countryOfOrigin", new FieldValue.Str("ES")),
            ("schoolAdmissionDate", new FieldValue.Date(new DateOnly(2023, 8, 31))));

    [Fact]
    public void WithoutTheRequestDocument_UsesPlainFieldNamesAndValues()
    {
        var narrative = Narrate(
            Ctx(("firstLanguage", new FieldValue.Uncertain(new FieldValue.Str("OTH"))),
                ("countryOfOrigin", new FieldValue.Str("ES")),
                ("schoolAdmissionDate", new FieldValue.Date(new DateOnly(2026, 5, 10)))),
            answers: null);

        Assert.Equal(
            ["The first language was not certain (believed Other than English). The rule needs a certain answer of “Other than English”."],
            narrative.Reasons);
        Assert.Contains("ES does not have English as an official language.", narrative.Passed);
    }

    [Fact]
    public void ARuleForAnotherWindowType_IsNotTheClosestRule()
    {
        var rules = new RuleSet("test", DateTimeOffset.UtcNow,
        [
            new OutcomeRules("X", "X",
            [
                new RuleBranch("KS4-ACC", DecisionStatus.AutoApproved, new Predicate.AllOf(
                [
                    new Predicate.FieldEq("checkingWindowType", new FieldValue.Str("KS4June")),
                ])),
                new RuleBranch("DEF", DecisionStatus.Scrutiny, Predicate.Otherwise.Instance),
            ]),
        ]);

        var narrative = DecisionNarrator.Narrate(
            new RulesEngineImpl().Evaluate(rules, Ctx(), Languages).Trace, DecisionStatus.Scrutiny, null);

        Assert.Equal("This went to Scrutiny because no rule for this checking window could approve or reject it.", narrative.Headline);
        Assert.Null(narrative.ReasonsIntro);
        Assert.Empty(narrative.Passed);
    }

    [Fact]
    public void AnOutcomeWithOnlyTheDefaultRule_SaysEachRequestGoesToScrutiny()
    {
        var rules = new RuleSet("test", DateTimeOffset.UtcNow,
            [new OutcomeRules("X", "X", [new RuleBranch("DEF", DecisionStatus.Scrutiny, Predicate.Otherwise.Instance)])]);

        var narrative = DecisionNarrator.Narrate(
            new RulesEngineImpl().Evaluate(rules, Ctx(), Languages).Trace, DecisionStatus.Scrutiny, null);

        Assert.Equal("This went to Scrutiny because every request of this type goes to Scrutiny.", narrative.Headline);
    }

    [Fact]
    public void ARuleThatOnlySendsToScrutiny_IsNotTheClosestRule()
    {
        // An unknown rule ranks first, but a Scrutiny rule could not have approved or rejected.
        var rules = Rules(
            new RuleBranch("SCR", DecisionStatus.Scrutiny,
                new Predicate.FieldEq("hasTerminalIllness", new FieldValue.Bool(true))),
            new RuleBranch("ACC", DecisionStatus.AutoApproved,
                new Predicate.FieldEq("firstLanguage", new FieldValue.Str("OTH"))));

        var narrative = Narrate(rules, Ctx(("firstLanguage", new FieldValue.Str("ENG"))), [FirstLanguageEnglish]);

        Assert.Equal("The closest rule could have approved it. It did not apply because:", narrative.ReasonsIntro);
        Assert.Equal(
            ["The answer to “What is the pupil's first language?” was “English”. The rule needs “Other than English”."],
            narrative.Reasons);
    }

    [Fact]
    public void AnOptionThatWasNotNeeded_IsNotAReason()
    {
        // The any passed on its second option, so its first option did not stop the rule.
        var rules = Rules(new RuleBranch("ACC", DecisionStatus.AutoApproved, new Predicate.AllOf(
        [
            new Predicate.AnyOf(
            [
                new Predicate.FieldEq("checkingWindowType", new FieldValue.Str("KS4June")),
                new Predicate.FieldEq("checkingWindowType", new FieldValue.Str("KS2")),
            ]),
            new Predicate.FieldEq("firstLanguage", new FieldValue.Str("OTH")),
        ])));

        var narrative = Narrate(rules, Ctx(("firstLanguage", new FieldValue.Str("ENG"))), [FirstLanguageEnglish]);

        Assert.Equal(
            ["The answer to “What is the pupil's first language?” was “English”. The rule needs “Other than English”."],
            narrative.Reasons);
        Assert.Equal(["The checking window type was KS2."], narrative.Passed);
    }

    [Fact]
    public void AFieldSetByOneOptionOfAQuestion_SaysIfTheAnswerIncludedIt()
    {
        var rules = Rules(new RuleBranch("REJ", DecisionStatus.AutoRejected,
            new Predicate.FieldEq("hasCriticalIllness12mPlus", new FieldValue.Bool(false))));
        var answer = Answer("life-limiting-illness-health-issue", "Which applies to the pupil?", "Critical illness for 12 months or more");

        var narrative = Narrate(rules, Ctx(("hasCriticalIllness12mPlus", new FieldValue.Bool(true))), [answer]);

        Assert.Equal("The closest rule could have rejected it. It did not apply because:", narrative.ReasonsIntro);
        Assert.Equal(
            ["The answer to “Which applies to the pupil?” included “Critical illness for 12 months or more”. The rule needs an answer that does not include it."],
            narrative.Reasons);
    }

    [Fact]
    public void ATraceCutShort_StillKnowsTheDefaultRule()
    {
        // The trace lost the default rule's conditions, but the rule is still the default.
        var trace = new DecisionTrace(
            [new BranchTrace("DEF", TraceResult.True, [], DecisionStatus.Scrutiny, IsDefault: true)], Truncated: true);

        var narrative = DecisionNarrator.Narrate(trace, DecisionStatus.Scrutiny, null);

        Assert.Equal("This went to Scrutiny because every request of this type goes to Scrutiny.", narrative.Headline);
    }

    [Fact]
    public void AMatchedRuleWithNoPartsToList_HasNoColon()
    {
        var trace = new DecisionTrace(
            [new BranchTrace("ACC", TraceResult.True, [], DecisionStatus.AutoApproved)], Truncated: true);

        var narrative = DecisionNarrator.Narrate(trace, DecisionStatus.AutoApproved, null);

        Assert.Equal("This was auto approved because it meets a rule that approves requests.", narrative.Headline);
        Assert.Empty(narrative.Passed);
    }

    [Fact]
    public void ASyntheticDecision_SaysTheEngineCouldNotCheckIt()
    {
        var narrative = DecisionNarrator.Narrate(
            DecisionTrace.FromNote("Could not parse 'not-a-date'."), DecisionStatus.Scrutiny, null);

        Assert.Equal(
            "This went to Scrutiny because the rules engine could not check this request. The technical detail below says why.",
            narrative.Headline);
    }

    [Fact]
    public void TheText_HasNoFieldNamesCodesOrRuleIds()
    {
        var narrative = Narrate(
            Ctx(("firstLanguage", FieldValue.Unknown.Instance),
                ("countryOfOrigin", new FieldValue.Str("ES")),
                ("schoolAdmissionDate", new FieldValue.Date(new DateOnly(2026, 5, 10)))),
            [FirstLanguageNotKnown, CountrySpain, StartedOn]);

        var text = string.Join(" ", new[] { narrative.Headline, narrative.ReasonsIntro, narrative.PassedIntro }
            .Concat(narrative.Reasons).Concat(narrative.Passed));
        foreach (var token in new[] { "firstLanguage", "countryOfOrigin", "schoolAdmissionDate", "OTH", "EAL-", "==", "\"" })
            Assert.DoesNotContain(token, text);
    }

    // --- helpers ---

    private static DecisionNarrative Narrate(RuleContext ctx, IReadOnlyList<AnswerRecord>? answers) =>
        Narrate(Eal(), ctx, answers);

    private static DecisionNarrative Narrate(RuleSet rules, RuleContext ctx, IReadOnlyList<AnswerRecord>? answers)
    {
        var decision = new RulesEngineImpl().Evaluate(rules, ctx, Languages);
        return DecisionNarrator.Narrate(decision.Trace, decision.Status, answers);
    }

    // The given rules, then a default rule that sends the request to Scrutiny.
    private static RuleSet Rules(params RuleBranch[] branches) =>
        new("test", DateTimeOffset.UtcNow,
            [new OutcomeRules("X", "X", [.. branches, new RuleBranch("DEF", DecisionStatus.Scrutiny, Predicate.Otherwise.Instance)])]);

    private static RuleSet Eal() =>
        new("test", DateTimeOffset.UtcNow,
        [
            new OutcomeRules("X", "X",
            [
                new RuleBranch("EAL-REJ-ENG", DecisionStatus.AutoRejected,
                    new Predicate.FieldEq("firstLanguage", new FieldValue.Str("ENG"))),
                new RuleBranch("EAL-ACC-KS4", DecisionStatus.AutoApproved, new Predicate.AllOf(
                [
                    new Predicate.FieldEq("checkingWindowType", new FieldValue.Str("KS4June")),
                    new Predicate.FieldEq("firstLanguage", new FieldValue.Str("OTH")),
                ])),
                new RuleBranch("EAL-ACC-KS2", DecisionStatus.AutoApproved, new Predicate.AllOf(
                [
                    new Predicate.FieldEq("checkingWindowType", new FieldValue.Str("KS2")),
                    new Predicate.FieldEq("firstLanguage", new FieldValue.Str("OTH")),
                    new Predicate.Not(new Predicate.OfficialLanguageIs("countryOfOrigin", "English")),
                    new Predicate.FieldCompare("schoolAdmissionDate", CompareOp.Gte,
                        new FieldValue.RelativeDate(new RelativeDateSpec.FirstSeptemberMinusYears(3))),
                ])),
                new RuleBranch("EAL-DEF", DecisionStatus.Scrutiny, Predicate.Otherwise.Instance),
            ]),
        ]);

    // A KS2 window whose PupilData exercise starts in 2026: three years back is 1 September 2023.
    private static RuleContext Ctx(params (string Field, FieldValue Value)[] fields)
    {
        var all = new Dictionary<string, FieldValue>(StringComparer.Ordinal)
        {
            ["checkingWindowType"] = new FieldValue.Str("KS2"),
            ["requestType"] = new FieldValue.Str("X"),
        };
        foreach (var (field, value) in fields)
            all[field] = value;
        return new RuleContext("X", "KS2", all, new DateOnly(2026, 11, 24));
    }

    private static AnswerRecord Answer(string questionId, string title, string value) =>
        new() { QuestionId = questionId, QuestionTitle = title, Type = "Radio", Value = value };
}
