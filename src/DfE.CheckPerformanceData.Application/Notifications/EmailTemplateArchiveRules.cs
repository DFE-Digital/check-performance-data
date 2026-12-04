namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The one place that decides whether a whole email template may be archived. A template is "in use"
/// while anything can still pick it to send: the code asks for the built-in templates by key, and a
/// notification rule names its template by key. (The general template in Email settings is a GOV.UK
/// Notify template id, not one of these, so it cannot point at a template here.)
/// </summary>
public static class EmailTemplateArchiveRules
{
    /// <summary>Plain-English reasons the template cannot be archived; empty when it can.</summary>
    public static IReadOnlyList<string> Reasons(string templateKey, IEnumerable<string> ruleNamesUsingIt)
    {
        var reasons = new List<string>();

        if (EmailTemplateCatalogue.SystemTemplates.Any(
                s => string.Equals(s.Key, templateKey, StringComparison.OrdinalIgnoreCase)))
        {
            reasons.Add("It is built in");
        }

        reasons.AddRange(ruleNamesUsingIt.Select(name => $"The email rule '{name}' uses it"));
        return reasons;
    }
}
