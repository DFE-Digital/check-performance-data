using DfE.CheckPerformanceData.Application.Journey;
using DfE.CheckPerformanceData.Application.Journey.NotOnRoll;
using NSubstitute;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DfE.CheckPerformanceData.Application.UnitTests.Journey;

/// <summary>
/// Fast tests for the evidence pages' conditional optionality, run against the real shipped
/// Remove_KS2.json and Remove_KS4June.json flows. The explanation is optional for the
/// child-missing-education and English-not-first-language paths in both flows, and for five
/// further KS2 reasons; the file upload stays mandatory unless the English-not-first-language
/// path also holds. The evidence-with-comments page waives its comments box for the two
/// deferred reasons.
/// </summary>
public class RemoveFlowEvidenceOptionalityTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly IReadOnlyList<IJourneyCondition> AllConditions =
        typeof(IJourneyCondition).Assembly
            .GetTypes()
            .Where(t => !t.IsAbstract && !t.IsInterface)
            .Where(t => t.IsAssignableTo(typeof(IJourneyCondition)))
            .Select(t => (IJourneyCondition)CreateWithStubbedServices(t))
            .ToList();

    private static object CreateWithStubbedServices(Type conditionType)
    {
        var ctor = conditionType.GetConstructors().OrderBy(c => c.GetParameters().Length).Last();
        var args = ctor.GetParameters()
            .Select(p => p.ParameterType == typeof(INotOnRollCollegeListProvider)
                ? new NoColleges()
                : Substitute.For([p.ParameterType], []))
            .ToArray();
        return ctor.Invoke(args);
    }

    [Fact(DisplayName = "KS2: child missing education makes the explanation optional, the file upload stays required")]
    public void Ks2ChildMissingEducation()
    {
        var (page, explanationId, uploadId) = LoadEvidencePage("Remove_KS2.json");
        var optional = OptionalFor(page, "child-missing-education");

        Assert.Contains(explanationId, optional);
        Assert.DoesNotContain(uploadId, optional);
    }

    [Theory]
    [InlineData("other")]
    [InlineData("believed-other")]
    [InlineData("chose-not-to-say")]
    [InlineData("not-known")]
    [InlineData("english")]
    [InlineData("believed-english")]
    public void Ks2EnglishNotFirstLanguage(string firstLanguage)
    {
        var (page, explanationId, uploadId) = LoadEvidencePage("Remove_KS2.json");
        var optional = OptionalFor(page, "english-not-first-language", firstLanguage);

        // Both questions are optional only for a qualifying first language; any other
        // language keeps both required.
        var qualifying = firstLanguage is "other" or "believed-other"
            or "chose-not-to-say" or "not-known";
        if (qualifying)
        {
            Assert.Contains(explanationId, optional);
            Assert.Contains(uploadId, optional);
        }
        else
        {
            Assert.DoesNotContain(explanationId, optional);
            Assert.DoesNotContain(uploadId, optional);
        }
    }

    [Fact(DisplayName = "KS2: English not first language with no first-language answer keeps both questions required")]
    public void Ks2EnglishNotFirstLanguageWithoutLanguageAnswer()
    {
        var (page, explanationId, uploadId) = LoadEvidencePage("Remove_KS2.json");
        var optional = OptionalFor(page, "english-not-first-language");

        // No first-language answer leaves the any-of undecided, so both stay required.
        Assert.DoesNotContain(explanationId, optional);
        Assert.DoesNotContain(uploadId, optional);
    }

    [Theory(DisplayName = "KS2: the waived reason {0} makes the explanation optional, the file upload stays required")]
    [InlineData("elective-home-education")]
    [InlineData("permanently-excluded")]
    [InlineData("permanently-left-england")]
    [InlineData("social-care-involvement")]
    [InlineData("life-limiting-illness")]
    public void Ks2WaivedReasonMakesExplanationOptional(string reason)
    {
        var (page, explanationId, uploadId) = LoadEvidencePage("Remove_KS2.json");
        var optional = OptionalFor(page, reason);

        Assert.Contains(explanationId, optional);
        Assert.DoesNotContain(uploadId, optional);
    }

    [Fact(DisplayName = "KS2: permanent exclusion is not waived, both questions stay required")]
    public void Ks2PermanentExclusionKeepsExplanationRequired()
    {
        var (page, explanationId, uploadId) = LoadEvidencePage("Remove_KS2.json");
        var optional = OptionalFor(page, "permanent-exclusion");

        Assert.DoesNotContain(explanationId, optional);
        Assert.DoesNotContain(uploadId, optional);
    }

    [Theory(DisplayName = "KS2 evidence with comments: the reason {0} makes the comments optional, the file upload stays required")]
    [InlineData("assessments-deferred")]
    [InlineData("added-after-summer-term")]
    public void Ks2DeferredReasonMakesCommentsOptional(string reason)
    {
        var (page, explanationId, uploadId) = LoadEvidencePage("Remove_KS2.json", "evidence-with-comments");
        var optional = OptionalFor(page, reason);

        Assert.Contains(explanationId, optional);
        Assert.DoesNotContain(uploadId, optional);
    }

    [Fact(DisplayName = "KS2 evidence with comments: a non-waived reason keeps the comments required")]
    public void Ks2DeferredPageOtherReasonKeepsCommentsRequired()
    {
        var (page, explanationId, uploadId) = LoadEvidencePage("Remove_KS2.json", "evidence-with-comments");
        var optional = OptionalFor(page, "child-missing-education");

        Assert.DoesNotContain(explanationId, optional);
        Assert.DoesNotContain(uploadId, optional);
    }

    [Fact(DisplayName = "KS4 June: child missing education makes the explanation optional, the file upload stays required")]
    public void Ks4JuneChildMissingEducation()
    {
        var (page, explanationId, uploadId) = LoadEvidencePage("Remove_KS4June.json");
        var optional = OptionalFor(page, "child-missing-education");

        Assert.Contains(explanationId, optional);
        Assert.DoesNotContain(uploadId, optional);
    }

    [Fact(DisplayName = "KS4 June: English not first language with a qualifying language keeps both questions optional")]
    public void Ks4JuneEnglishNotFirstLanguageUnchanged()
    {
        var (page, explanationId, uploadId) = LoadEvidencePage("Remove_KS4June.json");
        var optional = OptionalFor(page, "english-not-first-language", "other");

        Assert.Contains(explanationId, optional);
        Assert.Contains(uploadId, optional);
    }

    private static (JourneyPage, string, string) LoadEvidencePage(string flowFile, string pageId = "evidence")
    {
        var json = File.ReadAllText(Path.Combine(LocateFlowsDirectory(), flowFile));
        var flow = JsonSerializer.Deserialize<QuestionFlowConfig>(json, JsonOptions)
            ?? throw new InvalidOperationException($"{flowFile} failed to deserialize");

        var page = flow.Pages.Single(p => p.Id == pageId);
        var explanationId = page.Questions.First(q => q.Type == QuestionType.TextArea).Id;
        var uploadId = page.Questions.First(q => q.Type == QuestionType.FileUpload).Id;
        return (page, explanationId, uploadId);
    }

    private static IReadOnlySet<string> OptionalFor(JourneyPage page, string reason, string? firstLanguage = null)
    {
        var journey = new RequestState();
        journey.QuestionAnswers["reason"] = new QuestionAnswer { TextValue = reason };
        // Null leaves the first-language answer deliberately unset.
        if (firstLanguage is not null)
            journey.QuestionAnswers["first-language"] = new QuestionAnswer { TextValue = firstLanguage };
        var context = new JourneyConditionContext
        {
            Journey = journey,
            User = new JourneyUserContext { OrganisationUrn = "100000" },
        };

        return new QuestionOptionalityService(AllConditions)
            .GetConditionallyOptionalQuestionIds(page, context);
    }

    private static string LocateFlowsDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "DfE.CheckPerformanceData.Web", "Data", "QuestionFlows");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not find QuestionFlows directory");
    }

    private sealed class NoColleges : INotOnRollCollegeListProvider
    {
        public NotOnRollCollegeList Current => NotOnRollCollegeList.Empty;
    }
}
