namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Turns a rule's scope and template into one plain-English sentence, so a non-developer reading
/// the rules list can audit what each row actually does without decoding a path prefix.
/// </summary>
public static class NotificationRuleDescriber
{
    public static string Describe(
        string trigger, string scopePathPrefix, string templateDisplayName,
        string scopeListKey = "", string? listName = null)
    {
        if (trigger == EmailTemplateTriggers.ListJoined)
        {
            var list = string.IsNullOrEmpty(scopeListKey)
                ? "any mailing list"
                : $"the {(string.IsNullOrWhiteSpace(listName) ? scopeListKey : listName)} mailing list";
            return $"When someone joins {list}, email that person once using the {templateDisplayName} template.";
        }

        var normalised = NotificationRuleScope.Normalise(scopePathPrefix) ?? scopePathPrefix;
        var when = normalised.Length == 0
            ? "any page is published"
            : $"a page under /{normalised} is published";

        return $"When {when} and the editor chooses to notify, email everyone watching that page " +
               $"using the {templateDisplayName} template.";
    }
}
