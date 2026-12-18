namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One template a rule form may offer. <see cref="Trigger"/> is set only when the form
/// groups templates by trigger (a new rule, whose trigger is not fixed yet).</summary>
public sealed record RuleTemplateChoice(string Key, string Label, string? Trigger);

public sealed record RuleTemplateChoices(IReadOnlyList<RuleTemplateChoice> Choices, bool HasPublished);

/// <summary>One mailing list a rule form may offer. A rule can outlive its list; the stored key is
/// then kept as a deleted choice so the form keeps it selected.</summary>
public sealed record RuleListChoice(string Key, string Label, bool Deleted);

/// <summary>A mailing list's key and name, without its member counts.</summary>
public sealed record MailingListName(string Key, string Name);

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
            choices.Add(new RuleTemplateChoice(currentKey, $"{currentKey} — not published", null));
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
