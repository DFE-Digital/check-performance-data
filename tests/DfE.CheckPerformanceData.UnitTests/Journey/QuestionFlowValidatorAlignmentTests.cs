using System.Text.Json;
using System.Text.Json.Serialization;
using DfE.CheckPerformanceData.Application.Journey;
using DfE.CheckPerformanceData.Application.Journey.Validators;
using DfE.CheckPerformanceData.Domain.Enums;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Journey;

/// <summary>
/// Pins every name a shipped question-flow config references by string — <c>validator</c>
/// to an <see cref="IFormatValidator"/>, and <c>optionalWhen</c>/<c>visibleWhen</c> to an
/// <see cref="IJourneyCondition"/>. Nothing throws on an unresolved name at runtime: a
/// typo'd validator fails open (the format check is skipped, letting malformed answers
/// through) and a typo'd condition fails closed (the question stays mandatory, the option
/// stays hidden). Either way the config silently stops doing what it says.
/// </summary>
public sealed class QuestionFlowValidatorAlignmentTests
{
    // Mirrors FileSystemQuestionFlowClient's deserialization options.
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public void EveryReferencedValidatorName_HasAnImplementation()
    {
        var implementedNames = ImplementedValidatorNames();

        var referenced = AllFlowQuestions()
            .Where(q => !string.IsNullOrWhiteSpace(q.Question.Validator))
            .Select(q => (q.File, Name: q.Question.Validator!, q.Question.Id))
            .Distinct();

        foreach (var (file, name, questionId) in referenced)
        {
            Assert.True(implementedNames.Contains(name),
                $"{file}: question '{questionId}' references validator '{name}', but no " +
                $"IFormatValidator implements it — the format check would silently be skipped.");
        }
    }

    /// <summary>
    /// #863: code finds an answer by its role, so a role must name one question in a flow.
    /// Two questions with the same role would make the answer that code reads depend on the path.
    /// </summary>
    [Fact]
    public void A_role_occurs_at_most_once_in_a_flow()
    {
        var offenders = AllFlowQuestions()
            .Where(q => q.Question.Role is not null)
            .GroupBy(q => (q.File, q.Question.Role))
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key.File}: role {g.Key.Role} on {string.Join(", ", g.Select(q => q.Question.Id))}");

        Assert.Empty(offenders);
    }

    /// <summary>
    /// #863: submission copies the chosen option's meaning onto the answer for a Radio only. A
    /// meaning on another question type would be lost.
    /// </summary>
    [Fact]
    public void A_meaning_is_on_a_radio_option_only()
    {
        var offenders = AllFlowQuestions()
            .Where(q => q.Question.Type != QuestionType.Radio
                && (q.Question.Options ?? []).Any(o => o.Meaning is not null))
            .Select(q => $"{q.File}: {q.Question.Id}");

        Assert.Empty(offenders);
    }

    /// <summary>
    /// #863: the Zendesk ticket maps the whole-cohort answer by meaning. A cohort scope question
    /// must be a Radio that gives each option a meaning, or the ticket field stays empty.
    /// </summary>
    [Fact]
    public void A_cohort_scope_question_gives_each_option_a_meaning()
    {
        var offenders = AllFlowQuestions()
            .Where(q => q.Question.Role == QuestionRole.EnquiryCohortScope
                && (q.Question.Type != QuestionType.Radio
                    || (q.Question.Options ?? []).Count == 0
                    || q.Question.Options!.Any(o => o.Meaning is null)))
            .Select(q => $"{q.File}: {q.Question.Id}");

        Assert.Empty(offenders);
    }

    /// <summary>
    /// #591: a contentKey Checkbox gives the evidence page one guidance block for each ticked
    /// option. Two in one flow would multiply their lists into a block per pair, which nobody
    /// writes. Allowing it needs a rule for how the lists combine first.
    /// </summary>
    [Fact]
    public void NoFlowHasMoreThanOneContentKeyCheckbox()
    {
        var offenders = AllFlowQuestions()
            .Where(q => q.Question.Type == QuestionType.Checkbox && q.Question.ContentKey)
            .GroupBy(q => q.File)
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key}: {string.Join(", ", g.Select(q => q.Question.Id))}");

        Assert.Empty(offenders);
    }

    /// <summary>
    /// The same guard for <c>optionalWhen</c> / <c>visibleWhen</c> condition names. These fail
    /// closed rather than open — an unresolved name leaves a question mandatory and an option
    /// hidden — so a typo silently disables the behaviour the config was asking for instead of
    /// throwing anywhere. Nothing else would catch it.
    /// </summary>
    [Fact]
    public void EveryReferencedConditionName_HasAnImplementation()
    {
        var implementedNames = ImplementedConditionNames();

        var referenced = AllFlowQuestions()
            .SelectMany(q => ReferencedConditionNames(q.Question)
                .Select(name => (q.File, Name: name, q.Question.Id)))
            .Distinct();

        foreach (var (file, name, questionId) in referenced)
        {
            Assert.True(implementedNames.Contains(name),
$"{file}: question '{questionId}' references journey condition '{name}', but no " +
                $"IJourneyCondition implements it - the condition silently fails closed.");
        }
    }

    /// <summary>
    /// The guard above only proves a condition TYPE exists - it scans the assembly. It cannot tell
    /// the difference between "the condition was written" and "the running app has it", because
    /// <see cref="OptionVisibilityService"/> and <see cref="QuestionOptionalityService"/> resolve
    /// conditions from the container.
    ///
    /// So a condition class added without its DependencyManager line leaves every other test green
    /// while the app sees an unregistered name and fails CLOSED: the gated option silently
    /// disappears for every school, and the gated mandatory rule silently stays on. That is a
    /// worse outcome than the bug the condition was written to fix, and nothing else in the suite
    /// observes it.
    /// </summary>
    [Fact]
    public void EveryImplementedCondition_IsRegisteredInTheContainer()
    {
var services = new ServiceCollection();
        services.AddApplicationDependencies();

        // Read the service descriptors instead of calling GetServices. Resolving would CONSTRUCT
        // every condition, and a condition is entitled to take services the Application layer does
        // not register - the not-on-roll college list is registered by the web host alongside the
        // blob clients. Registration is a claim about which types are wired, so compare types and
        // leave construction to the host that actually owns those dependencies.
        var registered = services
            .Where(d => d.ServiceType == typeof(IJourneyCondition))
            .Select(d => d.ImplementationType)
            .OfType<Type>()
            .ToHashSet();

        foreach (var conditionType in ImplementedConditionTypes())
        {
            Assert.True(registered.Contains(conditionType),
                $"IJourneyCondition '{conditionType.Name}' exists in the assembly but is not " +
                "registered in DependencyManager - the app resolves no condition for the name, so " +
                "anything gated on it fails closed.");
        }
    }

    /// <summary>
    /// The same guard for a page's <c>requireAtLeastOneWhen</c>, which gates the "answer at least
    /// one of these" rule on a condition (e.g. only the "Other" not-on-roll reason must be
    /// evidenced). It fails closed — an unresolved name leaves the rule ON — so a typo silently
    /// makes evidence mandatory for every branch that shares the page. Also pins that the gate is
    /// never set without the flag it gates, which would be inert.
    /// </summary>
    [Fact]
    public void EveryReferencedPageConditionName_HasAnImplementation()
    {
        var implementedNames = ImplementedConditionNames();

        foreach (var (file, page) in AllFlowPages())
        {
            if (page.RequireAtLeastOneWhen is not { Count: > 0 } names) continue;

            Assert.True(page.RequireAtLeastOne,
                $"{file}: page '{page.Id}' sets requireAtLeastOneWhen but not requireAtLeastOne — " +
                "the gate has no rule to gate and does nothing.");

            foreach (var name in Names(names))
            {
                Assert.True(implementedNames.Contains(name),
                    $"{file}: page '{page.Id}' references journey condition '{name}', but no " +
                    "IJourneyCondition implements it — the requireAtLeastOne rule would silently " +
                    "stay on for every branch reaching the page.");
            }
        }
    }

    /// <summary>
    /// An answer test (<c>{ "answer": "q", "in": [...] }</c>) in <c>visibleWhen</c>,
    /// <c>optionalWhen</c> or <c>requireAtLeastOneWhen</c> must name a question in the same flow
    /// file that has options and one answer (not a checkbox list), and each value must be one of
    /// its options. A wrong id or value is undecided or never true, so the gate silently fails
    /// closed.
    /// </summary>
    [Fact]
    public void EveryAnswerTest_NamesAChoiceQuestionAndItsValues()
    {
        foreach (var flow in AllFlowPages().GroupBy(p => p.File))
        {
            var questions = flow.SelectMany(p => p.Page.Questions)
                .GroupBy(q => q.Id).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

            var tests = flow.SelectMany(p =>
                    Leaves(p.Page.RequireAtLeastOneWhen).Select(t => (Where: $"page '{p.Page.Id}'", Test: t))
                    .Concat(p.Page.Questions.SelectMany(q =>
                        Leaves(q.OptionalWhen).Concat(Leaves(q.VisibleWhen))
                            .Concat((q.Options ?? []).SelectMany(o => Leaves(o.VisibleWhen)))
                            .Select(t => (Where: $"question '{p.Page.Id}/{q.Id}'", Test: t)))))
                .Where(t => t.Test.IsAnswerTest);

            foreach (var (where, test) in tests)
            {
                Assert.True(questions.TryGetValue(test.Answer!, out var target),
                    $"{flow.Key}: {where} tests the answer to '{test.Answer}', which is not a question in this flow.");
                Assert.True(target!.Options is { Count: > 0 } && target.Type != QuestionType.Checkbox,
                    $"{flow.Key}: {where} tests '{test.Answer}', which is not a question with one chosen option.");
                foreach (var value in test.In ?? [])
                {
                    Assert.True(target.Options!.Any(o => o.Value == value),
                        $"{flow.Key}: {where} tests '{test.Answer}' for '{value}', which is not one of its options.");
                }
            }
        }
    }

    /// <summary>
    /// Pins the scenario-006 invalid-date wording. The removal journeys substitute the
    /// question's own <c>validationFailure</c> for every invalid-date failure, so this string
    /// is the message users see — a copy edit here changes what gets shown. The generic EAL
    /// wording must NOT replace it (that page is excluded from the substitution).
    /// </summary>
    [Fact]
    public void PermanentlyLeftEngland_RollDateValidationFailure_IsThePinnedWording()
    {
        var page = AllFlowPages().Single(p => p.File == "Remove_KS4June.json" && p.Page.Id == "permanently-left-england-questions");

        var validationFailure = page.Page.Questions
            .Single(q => q.Id == "date-removed-from-roll")
            .ValidationFailure;

        Assert.Equal(
            "Enter the date {pupilName} was removed from your school roll",
            validationFailure);
    }

    /// <summary>
    /// Pins the issue-496 label wording on the KS4 Remove "permanent-exclusion" page. The
    /// question's <c>title</c> substitutes the pupil's name at render time; the design copy adds
    /// "permanently" and must NOT gain a "the" before the name (the Figma note: ignore the word
    /// "the" before the student name). Hint and help copy are unchanged by design.
    /// </summary>
    [Fact]
    public void PermanentExclusion_DfeNumberTitle_IsThePinnedWording()
    {
        var page = AllFlowPages().Single(p => p.File == "Remove_KS4June.json" && p.Page.Id == "permanent-exclusion");

        var question = page.Page.Questions.Single(q => q.Id == "permanent-exclusion-dfe-number");

        Assert.Equal(
            "What is the DfE number of the school which permanently excluded {pupilName}?",
            question.Title);
        Assert.DoesNotContain("the {pupilName}", question.Title);
        Assert.Equal("For example, 123/4567 or 1234567", question.Hint);
        Assert.Equal("How can I find a DfE number?", question.QuestionHelpTitle);
    }

    /// <summary>
    /// Pins the issue-496 error wording (FR-004) on the same question. Every failure — blank or
    /// malformed — must surface this one message: the config's <c>validationFailure</c> covers the
    /// blank case and the <c>PermanentExclusionDfeNumber</c> validator's
    /// <see cref="IFormatValidator.FailureMessage"/> the malformed case, so both must read
    /// identically to this pinned copy (see WholeNumberFormatValidator's doc comment for the rule).
    /// </summary>
    [Fact]
    public void PermanentExclusion_DfeNumberValidationFailure_IsThePinnedWording()
    {
        var page = AllFlowPages().Single(p => p.File == "Remove_KS4June.json" && p.Page.Id == "permanent-exclusion");

        var question = page.Page.Questions.Single(q => q.Id == "permanent-exclusion-dfe-number");

        Assert.Equal("PermanentExclusionDfeNumber", question.Validator);
        Assert.Equal(
            "Enter the 7 digit DfE number of the school which permanently excluded the pupil",
            question.ValidationFailure);
    }

    /// <summary>
    /// Pins the other four DfE-number questions byte-for-byte (FR-008): the issue-496 wording names
    /// the school that excluded the pupil, which is TRUE ONLY of the permanent-exclusion page, so
    /// none of its four siblings in the KS4 Remove flow change. Their copy (and their DfeNumber
    /// validator and required-message) is pinned here so a future edit to the permanent-exclusion
    /// question cannot be Copy-Paste'd onto a sibling by mistake.
    /// </summary>
    [Fact]
    public void OtherDfeNumberQuestions_KeepTheirExistingWording()
    {
        (string PageId, string QuestionId, string Title, string? ValidationFailure, bool Optional)[] pinned =
        [
            ("permanently-excluded", "permanently-excluded-dfe-number",
                "What is the DfE number of the school {pupilName} went to?", null, true),
            ("dual-registered-moved", "dual-registered-moved-dfe-number",
                "What is the DfE number of the school where accountability for {pupilName} should be transferred to?",
                "Enter the DfE number of the school where accountability for {pupilName} should be transferred to", false),
            ("completed-ks4-elsewhere", "completed-ks4-elsewhere-dfe-number",
                "What is the DfE number of the school or college where {pupilName} completed KS4?",
                "Enter the DfE number of the school or college where {pupilName} completed KS4", false),
            ("year-group-change-higher", "year-group-higher-dfe-number",
                "What is the DfE number of the school {pupilName} was previously reported at the year of KS4?",
                "Enter the DfE number of the school {pupilName} was previously reported at in the year of KS4", false)
        ];

        foreach (var (pageId, questionId, title, validationFailure, optional) in pinned)
        {
            var page = AllFlowPages().Single(p => p.File == "Remove_KS4June.json" && p.Page.Id == pageId);
            var question = page.Page.Questions.Single(q => q.Id == questionId);

            Assert.Equal(title, question.Title);
            Assert.Equal("DfeNumber", question.Validator);
            Assert.Equal(validationFailure, question.ValidationFailure);
            Assert.Equal(optional, question.Optional);
        }
    }

    /// <summary>
    /// AB#304117: the KS4 Remove "Child missing education" page offers exactly Ground H, Ground I
    /// and Other, in that order. The option *values* are what the rules engine reads
    /// (AnswerFieldMap copies <c>why-removed</c> into <c>childMissingEducationGround</c>, and the
    /// seed's <c>PMIE-OTHER-REJ</c> branch compares against "other"), so a renamed value would
    /// silently route every Other request to Scrutiny instead of auto-rejecting it. The two
    /// Ground options are pinned byte-for-byte because only Other may auto-reject.
    /// </summary>
    [Fact]
    public void ChildMissingEducation_WhyRemoved_OffersGroundHGroundIAndOther()
    {
        var page = AllFlowPages().Single(p => p.File == "Remove_KS4June.json" && p.Page.Id == "child-missing-education");

        var question = page.Page.Questions.Single(q => q.Id == "why-removed");
        Assert.Equal(QuestionType.Radio, question.Type);
        Assert.NotNull(question.Options);

        Assert.Equal(
            ["not-returned-after-agreed-leave", "no-agreed-leave-or-reason", "other"],
            question.Options!.Select(o => o.Value).ToArray());

        var groundH = question.Options[0];
        Assert.Equal("Not come back after an agreed period of leave", groundH.Label);
        Assert.Equal(
            "<a class=\"govuk-link\" href=\"https://www.legislation.gov.uk/uksi/2024/208/made\">Ground H (regulation 9(1)(h) of the School Attendance Regulations 2024)</a>",
            groundH.SubLabel);

        var groundI = question.Options[1];
        Assert.Equal("Been absent for a long time with no agreed leave and no clear reason", groundI.Label);
        Assert.Equal(
            "<a class=\"govuk-link\" href=\"https://www.legislation.gov.uk/uksi/2024/208/made\">Ground I (regulation 9(1)(i) of the School Attendance Regulations 2024)</a>",
            groundI.SubLabel);

        var other = question.Options[2];
        Assert.Equal("Other", other.Label);
        Assert.Null(other.SubLabel);
        Assert.Null(other.NextPageId); // the page's own nextPageId ("evidence") applies to every option
    }

    // Answer tests name no class, so only the names are returned.
    // EveryAnswerTest_NamesAChoiceQuestionAndItsValues checks the answer tests.
    private static IEnumerable<string> ReferencedConditionNames(Question question)
    {
        foreach (var name in Names(question.OptionalWhen))
            yield return name;

        // Question-level visibility (issue #577) — a name here hides the whole question.
        foreach (var name in Names(question.VisibleWhen))
            yield return name;

        foreach (var option in question.Options ?? [])
        foreach (var name in Names(option.VisibleWhen))
            yield return name;
    }

    private static IEnumerable<string> Names(IReadOnlyList<JourneyConditionRef>? refs)
        => Leaves(refs).Where(r => !r.IsAnswerTest).Select(r => r.Name!);

    // The fact and answer tests in a list, with each anyOf replaced by its entries.
    private static IEnumerable<JourneyConditionRef> Leaves(IReadOnlyList<JourneyConditionRef>? refs)
        => (refs ?? []).SelectMany(r => r.IsAnyOf ? Leaves(r.AnyOf) : [r]);

    private static IEnumerable<Type> ImplementedConditionTypes()
        => typeof(IJourneyCondition).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsInterface: false }
                && typeof(IJourneyCondition).IsAssignableFrom(t));

    private static HashSet<string> ImplementedConditionNames()
    {
        return ImplementedConditionTypes()
            .Select(t => CreateWithSubstitutes<IJourneyCondition>(t).Name)
            .ToHashSet(StringComparer.Ordinal);
    }

    // A condition may take services (school.isOnNotOnRollList reads the college list), so each
    // constructor parameter gets a substitute. Name must not depend on them.
    private static T CreateWithSubstitutes<T>(Type type)
    {
        var constructor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var arguments = constructor.GetParameters()
            .Select(p => Substitute.For([p.ParameterType], []))
            .ToArray();
        return (T)constructor.Invoke(arguments);
    }

    private static HashSet<string> ImplementedValidatorNames()
    {
        var validatorTypes = typeof(IFormatValidator).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsInterface: false }
                && typeof(IFormatValidator).IsAssignableFrom(t));

        return validatorTypes
            .Select(t => ((IFormatValidator)Activator.CreateInstance(t)!).Name)
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// A single-question page must NOT set a page-level <c>title</c>.
    ///
    /// <c>JourneyViewModelBuilder</c> sets <c>IsPageHeading = isSingleQuestion &amp;&amp;
    /// string.IsNullOrEmpty(page.Title)</c>, and <c>Page.cshtml</c> renders its own <c>h1</c> only
    /// when the page has MORE than one question. So a single-question page that also sets a page
    /// title renders no <c>h1</c> at all — that title feeds only the browser title, and the
    /// question's legend/label drops from <c>--l</c> to <c>--m</c>.
    ///
    /// A page with no heading is a WCAG 2.2 AA failure that nothing else notices: the page still
    /// renders, still validates and still submits. Use <c>pageTitle</c> when the browser title needs
    /// to differ from the question (e.g. to keep a pupil name out of it).
    /// </summary>
    [Fact]
    public void SingleQuestionPages_LeaveThePageTitleEmpty_SoTheQuestionBecomesTheHeading()
    {
        foreach (var (file, page) in AllFlowPages())
        {
            if (page.Type != PageType.Question || page.Questions.Count != 1) continue;

            Assert.True(string.IsNullOrEmpty(page.Title),
                $"{file}: page '{page.Id}' has a single question but also sets a page-level title " +
                $"('{page.Title}'), which suppresses IsPageHeading and leaves the page with no <h1>. " +
                "Remove the page title; use 'pageTitle' if the browser title must differ.");
        }
    }

    /// <summary>
    /// The other half of the same rule, and the one the accessibility audit caught (#375): every
    /// page that does NOT hand its heading to a single question must set a <c>title</c>, because
    /// nothing else supplies one.
    ///
    /// <c>Page.cshtml</c> renders <c>ResolvedTitle</c> as the <c>h1</c> only when it is non-null,
    /// so a multi-question <c>Question</c> page or a <c>Content</c> page with no title renders no
    /// heading at all. <c>EvidenceUpload.cshtml</c> guards on the same condition.
    /// <c>ResultDetails.cshtml</c> and <c>QualificationDetails.cshtml</c> render the <c>h1</c>
    /// unconditionally, which is worse rather than better — an absent title gives an empty
    /// heading, which a screen reader announces as nothing.
    ///
    /// Eight pages in Remove_KS4June.json were in this state when the audit ran. The failure is
    /// invisible without a screen reader: the page renders, validates and submits exactly as it
    /// should, and the browser title is populated from <c>pageTitle</c> either way.
    /// </summary>
    [Fact]
    public void PagesWithoutASingleQuestionHeading_SetATitle_SoTheyRenderAnH1()
    {
        // PupilSearch, ResultSearch and QualificationSearch are excluded: their views build the
        // heading themselves (a govuk-label-wrapper h1 around the search input, or a hard-coded
        // fallback), so the rule for them is not "a title is present".
        PageType[] needATitle =
        [
            PageType.Content, PageType.EvidenceUpload,
            PageType.ResultDetails, PageType.QualificationDetails
        ];

        foreach (var (file, page) in AllFlowPages())
        {
            var singleQuestionSuppliesTheHeading =
                page.Type == PageType.Question && page.Questions.Count == 1;
            if (singleQuestionSuppliesTheHeading) continue;

            if (page.Type != PageType.Question && !needATitle.Contains(page.Type)) continue;

            Assert.False(string.IsNullOrWhiteSpace(page.Title),
                $"{file}: page '{page.Id}' ({page.Type}, {page.Questions.Count} questions) sets no " +
                "title, so nothing renders an <h1> — no question is promoted to the heading and the " +
                "page-level heading needs a title to render. Add 'title'; keep 'pageTitle' for the " +
                "browser title if it must differ.");
        }
    }

    /// <summary>
    /// #544: a date error states the expected format, in the same words on every journey.
    /// <c>JourneyValidationService</c> builds it from the question's <c>validationFailure</c>
    /// followed by "in the format dd mm yyyy", so every date question must carry one (an optional
    /// one too: a part-filled optional date is still checked), and must not repeat the format
    /// itself or the error says it twice.
    /// </summary>
    [Fact]
    public void DateQuestions_HaveAValidationFailure_ThatDoesNotSpellOutTheFormat()
    {
        foreach (var (file, question) in AllFlowQuestions())
        {
            if (question.Type != QuestionType.Date) continue;

            Assert.False(string.IsNullOrWhiteSpace(question.ValidationFailure),
                $"{file}: date question '{question.Id}' has no validationFailure, so its error " +
                $"falls back to a generic message that does not name the date.");
            Assert.False(question.ValidationFailure!.Contains("dd mm yyyy", StringComparison.OrdinalIgnoreCase),
                $"{file}: date question '{question.Id}' spells out the format in its validationFailure " +
                $"('{question.ValidationFailure}'). The validator appends it, so this shows it twice.");
        }
    }

    /// <summary>
    /// An optional question's title must not spell out "(optional)" — <c>JourneyViewModelBuilder</c>
    /// appends it, so a title containing it renders "… (optional) (optional)".
    /// </summary>
    [Fact]
    public void OptionalQuestions_DoNotRepeatTheOptionalSuffixInTheirTitle()
    {
        foreach (var (file, question) in AllFlowQuestions())
        {
            if (!question.Optional) continue;

            Assert.False(question.Title.Contains("(optional)", StringComparison.OrdinalIgnoreCase),
                $"{file}: optional question '{question.Id}' spells out \"(optional)\" in its title " +
                $"('{question.Title}'). The view model appends it, so this renders it twice.");
        }
    }

    /// <summary>
    /// A Checkbox option's nextPageId could only ever be ambiguous — several boxes may be
    /// ticked — so the engine ignores it and the page's own nextPageId decides. A config that
    /// sets one is silently not doing what it says, which is what this pins.
    /// </summary>
    [Fact]
    public void NoCheckboxOption_TriesToBranchTheFlow()
    {
        foreach (var (file, question) in AllFlowQuestions())
        {
            if (question.Type != QuestionType.Checkbox) continue;

            Assert.NotNull(question.Options);
            Assert.NotEmpty(question.Options!);
            Assert.All(question.Options!, option =>
                Assert.True(option.NextPageId is null,
                    $"{file}: checkbox question '{question.Id}' option '{option.Value}' sets " +
                    "nextPageId, but a multi-select cannot branch — the page's nextPageId decides."));
        }
    }

    /// <summary>
    /// The removal reason "Other" on a 16-19 window asks which years to remove the student from
    /// before it asks for evidence. Pinned because the reason option's nextPageId is the only
    /// thing that puts the page in the flow — repointing it back at "evidence" would drop the
    /// question with nothing else failing.
    /// </summary>
    [Fact]
    public void RemovePost16_OtherReason_AsksWhichYearsBeforeEvidence()
    {
        var pages = AllFlowPages().Where(p => p.File == "Remove_Post16.json").Select(p => p.Page).ToList();

        var reason = pages.Single(p => p.Id == "reason").Questions.Single(q => q.Id == "reason");
        var other = reason.Options!.Single(o => o.Value == "other");
        Assert.Equal("other", other.NextPageId);

        var years = pages.Single(p => p.Id == "other");
        Assert.Equal("other-evidence", years.NextPageId);
        var question = Assert.Single(years.Questions);
        Assert.Equal(QuestionType.Checkbox, question.Type);
        Assert.Equal(3, question.Options!.Count);
    }

    /// <summary>
    /// The comments box on a KS4 evidence page adds brief context to the evidence, not an
    /// extended explanation, so it takes at most 500 characters (#516 for KS4 June, #749 for KS4
    /// Autumn). Other windows keep theirs.
    /// </summary>
    [Fact]
    public void Ks4EvidencePages_LimitTheirCommentsTo500Characters()
    {
        var textAreas = AllFlowPages()
            .Where(p => (p.File.EndsWith("_KS4June.json") || p.File.EndsWith("_KS4Autumn.json"))
                        && p.Page.Type == PageType.EvidenceUpload)
            .SelectMany(p => p.Page.Questions
                .Where(q => q.Type == QuestionType.TextArea)
                .Select(q => (p.File, PageId: p.Page.Id, Question: q)))
            .ToList();

        Assert.NotEmpty(textAreas);
        foreach (var (file, pageId, question) in textAreas)
            Assert.True(question.CharacterLimit == 500,
                $"{file}: '{pageId}/{question.Id}' allows {question.CharacterLimit} characters, not 500.");
    }

    /// <summary>
    /// #747: every merge journey has the same selection shape, whatever the window type. The first
    /// record is an included pupil (<c>primary</c>, <c>Included</c>); the second may be any pupil of
    /// the school (<c>match</c>, <c>All</c>), and the engine drops the first record from the second
    /// page's suggestions and refuses a same-record post because the key is <c>match</c>. The two
    /// pages follow each other, and neither narrows the search: since #716 both find a pupil by
    /// first name, last name, CYPMD ID, UPN or date of birth, as their hint says. A merge flow that
    /// breaks the shape would let a school pick a non-included first record, or lose the same-record
    /// guard, with nothing at run time to say so.
    /// </summary>
    [Fact]
    public void EveryMergeFlow_SelectsAnIncludedFirstRecord_ThenAnyOtherRecordOfTheSchool()
    {
        var mergeFlows = Directory.GetFiles(LocateFlowsDirectory(), "Merge_*.json").Order().ToList();
        Assert.NotEmpty(mergeFlows);

        foreach (var file in mergeFlows)
        {
            var name = Path.GetFileName(file);
            var config = JsonSerializer.Deserialize<QuestionFlowConfig>(File.ReadAllText(file), JsonOptions)!;
            var searches = config.Pages.Where(p => p.Type == PageType.PupilSearch).ToList();

            Assert.True(searches.Count == 2,
                $"{name}: a merge flow has two pupil search pages, not {searches.Count}.");

            var first = searches[0];
            var second = searches[1];
            Assert.True(config.FirstPageId == first.Id,
                $"{name}: the journey starts at '{config.FirstPageId}', not at the first record page '{first.Id}'.");
            Assert.True(first.PupilKey == JourneyPage.PrimaryKey,
                $"{name}: '{first.Id}' has pupilKey '{first.PupilKey}', not '{JourneyPage.PrimaryKey}'.");
            Assert.True(first.PupilFilter == PupilFilter.Included,
                $"{name}: '{first.Id}' searches '{first.PupilFilter}', not Included.");
            Assert.True(first.NextPageId == second.Id,
                $"{name}: '{first.Id}' goes to '{first.NextPageId}', not to the second record page '{second.Id}'.");
            Assert.True(second.PupilKey == JourneyPage.MatchKey,
                $"{name}: '{second.Id}' has pupilKey '{second.PupilKey}', not '{JourneyPage.MatchKey}'.");
            Assert.True(second.PupilFilter == PupilFilter.All,
                $"{name}: '{second.Id}' searches '{second.PupilFilter}', not All.");
            Assert.False(string.IsNullOrWhiteSpace(second.ValidationFailure),
                $"{name}: '{second.Id}' has no validationFailure, which is the message the same-record guard shows.");

            foreach (var page in searches)
                Assert.True(page.PupilSearchField is null or PupilSearchField.All,
                    $"{name}: '{page.Id}' narrows the search to '{page.PupilSearchField}'. Since #716 a merge " +
                    "search page finds a pupil by name, CYPMD ID, UPN or date of birth, as its hint says.");
        }
    }

    private static IEnumerable<(string File, Question Question)> AllFlowQuestions() =>
        AllFlowPages().SelectMany(p => p.Page.Questions.Select(q => (p.File, q)));

    private static IEnumerable<(string File, JourneyPage Page)> AllFlowPages()
    {
        foreach (var file in Directory.GetFiles(LocateFlowsDirectory(), "*.json").Order())
        {
            var config = JsonSerializer.Deserialize<QuestionFlowConfig>(File.ReadAllText(file), JsonOptions)!;
            foreach (var page in config.Pages)
                yield return (Path.GetFileName(file), page);
        }
    }

    private static string LocateFlowsDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(
                dir.FullName,
                "src", "DfE.CheckPerformanceData.Web", "Data", "QuestionFlows");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Could not locate src/DfE.CheckPerformanceData.Web/Data/QuestionFlows from " +
            AppContext.BaseDirectory);
    }
}
