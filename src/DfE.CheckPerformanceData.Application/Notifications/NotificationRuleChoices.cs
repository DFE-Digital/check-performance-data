namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Which templates and lists a rule form offers.</summary>
public static class NotificationRuleChoices
{
    /// <summary>
    /// Only templates with a published version are offered, so a rule cannot point at words nobody
    /// would receive. A null trigger offers the templates of both triggers (a new rule can change
    /// its trigger without JavaScript), grouped by trigger. A rule that exists keeps its trigger,
    /// so only that trigger's templates are offered. When the rule's current template is missing or
    /// unpublished, its key is still included, labelled, so the form round-trips without switching
    /// to a different template.
    /// </summary>
    public static RuleTemplateChoices Templates(
        IEnumerable<EmailTemplateSummary> all, string? currentKey, string? trigger)
    {
        var offered = trigger is null
            ? new[] { EmailTemplateTriggers.PagePublished, EmailTemplateTriggers.ListJoined }
            : new[] { trigger };

        var published = all
            .Where(t => t.PublishedVersion is not null && offered.Contains(t.Trigger))
            .OrderBy(t => t.Trigger == EmailTemplateTriggers.PagePublished ? 0 : 1)
            .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .Select(t => new RuleTemplateChoice(
                t.Key, $"{t.Name} (version {t.PublishedVersion})", trigger is null ? t.Trigger : null))
            .ToList();

        var choices = new List<RuleTemplateChoice>(published);
        if (currentKey is not null && choices.All(c => c.Key != currentKey))
        {
            // A template published for the other trigger is not unpublished: say what is true.
            var publishedElsewhere = all.Any(t => t.Key == currentKey && t.PublishedVersion is not null);
            var note = publishedElsewhere ? "published for another email" : "not published";
            choices.Add(new RuleTemplateChoice(currentKey, $"{currentKey} — {note}", null));
        }

        return new RuleTemplateChoices(choices, published.Count > 0);
    }

    /// <summary>Each list by name. A stored key with no list is kept as a "(deleted list)" choice.</summary>
    public static IReadOnlyList<RuleListChoice> Lists(IEnumerable<MailingListName> lists, string? storedKey)
    {
        var ordered = lists.OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var choices = ordered.Select(l => new RuleListChoice(l.Key, l.Name, false)).ToList();
        if (!string.IsNullOrEmpty(storedKey) && ordered.All(l => l.Key != storedKey))
        {
            choices.Add(new RuleListChoice(storedKey, $"{storedKey} (deleted list)", true));
        }

        return choices;
    }
}
