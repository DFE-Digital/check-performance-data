using DfE.CheckPerformanceData.Application.RulesEngine;

namespace DfE.CheckPerformanceData.Application.AdminRequests;

/// <summary>
/// Plain English for rule fields and their coded values, for the decision explanation (#995).
/// The explanation uses a question title and an answer label when the request has them. These
/// words are for a field that no question sets, and for a value that a rule needs.
/// </summary>
public static class FieldPhrases
{
    // Noun phrases that read well after "The" at the start of a sentence. A field that is not
    // here uses its FieldLabels words.
    private static readonly IReadOnlyDictionary<string, string> Phrases =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["checkingWindowType"] = "the checking window type",
            ["requestType"] = "the request type",
            ["inclusionFlag"] = "the inclusion code (Pincl)",
            ["firstLanguage"] = "the first language",
            ["countryOfOrigin"] = "the country the pupil came from",
            ["isAddBack"] = "the answer to “was the pupil added back (Pincl 403)?”",
            ["schoolAdmissionDate"] = "the date the pupil started at this school",
            ["firstSchoolAdmissionDate"] = "the date the pupil first started school in England",
            ["dateOfArrivalInEngland"] = "the date the pupil arrived in England",
            ["hasSupportingEvidence"] = "the answer to “was supporting evidence given?”",
            ["pupilAge"] = "the pupil's age",
        };

    // Coded values that a rule compares, with the words the journey shows for them.
    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Values =
        new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal)
        {
            ["firstLanguage"] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["ENG"] = "English",
                ["OTH"] = "Other than English",
            },
            ["checkingWindowType"] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["KS4June"] = "KS4 June",
                ["KS4Autumn"] = "KS4 Autumn",
                ["Post16"] = "16 to 19",
            },
        };

    /// <summary>A noun phrase for <paramref name="field"/>, in lower case, that starts with "the".</summary>
    public static string For(string? field)
    {
        if (field is null) return "the value";
        if (Phrases.TryGetValue(field, out var phrase)) return phrase;
        var label = FieldLabels.For(field);
        return label.Length == 0 ? "the value" : "the " + char.ToLowerInvariant(label[0]) + label[1..];
    }

    /// <summary>The words for a coded value of <paramref name="field"/>, or the value itself.</summary>
    public static string Value(string? field, string value) =>
        field is not null && Values.TryGetValue(field, out var map) && map.TryGetValue(value, out var words)
            ? words
            : value;
}
