using DfE.CheckPerformanceData.Application.Notifications;
using Xunit;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// Which templates and lists a rule form offers. The controller only maps these to a select list.
public sealed class NotificationRuleChoicesTests
{
    private static EmailTemplateSummary Template(
        string key, string name, string trigger = EmailTemplateTriggers.PagePublished, int? published = 1) => new()
    {
        Id = Guid.NewGuid(), Key = key, Name = name, Trigger = trigger, PublishedVersion = published, LatestVersion = 1
    };

    [Fact]
    public void Templates_OfferOnlyPublishedOnes_OfTheRulesOwnTrigger()
    {
        var all = new[]
        {
            Template("a-key", "A", published: 2),
            Template("b-key", "B", published: null),
            Template("c-key", "C", EmailTemplateTriggers.ListJoined)
        };

        var result = NotificationRuleChoices.Templates(all, currentKey: null, EmailTemplateTriggers.PagePublished);

        var only = Assert.Single(result.Choices);
        Assert.Equal(("a-key", "A (version 2)", (string?)null), (only.Key, only.Label, only.Trigger));
        Assert.True(result.HasPublished);
    }

    [Fact]
    public void Templates_ForANewRule_OfferBothTriggersGroupedByTrigger_PagePublishedFirst()
    {
        var all = new[]
        {
            Template("welcome", "Welcome", EmailTemplateTriggers.ListJoined),
            Template("zeta", "Zeta"),
            Template("alpha", "alpha")
        };

        var result = NotificationRuleChoices.Templates(all, null, trigger: null);

        Assert.Equal(["alpha", "zeta", "welcome"], result.Choices.Select(c => c.Key));
        Assert.Equal(
            [EmailTemplateTriggers.PagePublished, EmailTemplateTriggers.PagePublished, EmailTemplateTriggers.ListJoined],
            result.Choices.Select(c => c.Trigger));
    }

    [Fact]
    public void Templates_KeepTheCurrentKey_WhenItIsUnpublished_ButSayNothingIsPublished()
    {
        var result = NotificationRuleChoices.Templates(
            [Template("b-key", "B", published: null)], "b-key", EmailTemplateTriggers.PagePublished);

        var choice = Assert.Single(result.Choices);
        Assert.Equal("b-key", choice.Key);
        Assert.Contains("not published", choice.Label);
        Assert.False(result.HasPublished);
    }

    // A template that is published, but for the other trigger, is not "not published". The label
    // must not tell the admin to publish something that already is.
    [Fact]
    public void Templates_LabelATemplatePublishedForAnotherEmail_AsSuch()
    {
        var result = NotificationRuleChoices.Templates(
            [Template("w-key", "W", EmailTemplateTriggers.ListJoined, published: 2)], "w-key", EmailTemplateTriggers.PagePublished);

        var choice = Assert.Single(result.Choices);
        Assert.Contains("published for another email", choice.Label);
        Assert.DoesNotContain("not published", choice.Label);
    }

    [Fact]
    public void Templates_DoNotRepeatTheCurrentKey_WhenItIsPublished()
    {
        var result = NotificationRuleChoices.Templates([Template("a-key", "A")], "a-key", EmailTemplateTriggers.PagePublished);

        Assert.Single(result.Choices);
    }

    [Fact]
    public void Lists_AreOrderedByNameIgnoringCase()
    {
        var result = NotificationRuleChoices.Lists(
            [new MailingListName("z", "zebra"), new MailingListName("a", "Apple")], storedKey: null);

        Assert.Equal(["a", "z"], result.Select(c => c.Key));
        Assert.All(result, c => Assert.False(c.Deleted));
    }

    [Fact]
    public void Lists_KeepAStoredKeyWhoseListIsGone_AsADeletedChoice()
    {
        var result = NotificationRuleChoices.Lists([new MailingListName("news", "News")], "old-list");

        var kept = result[^1];
        Assert.Equal(("old-list", "old-list (deleted list)", true), (kept.Key, kept.Label, kept.Deleted));
    }

    [Fact]
    public void Lists_DoNotAddADeletedChoice_ForALiveStoredKey()
    {
        Assert.Single(NotificationRuleChoices.Lists([new MailingListName("news", "News")], "news"));
    }
}
