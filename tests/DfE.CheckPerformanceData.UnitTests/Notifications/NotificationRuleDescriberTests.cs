using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class NotificationRuleDescriberTests
{
    [Fact]
    public void SiteWideRule_ReadsAsAnyPage()
    {
        var sentence = NotificationRuleDescriber.Describe(
            EmailTemplateTriggers.PagePublished, "", "Page changed");

        Assert.Equal(
            "When any page is published and the editor chooses to notify, email everyone watching " +
            "that page using the Page changed template.",
            sentence);
    }

    [Fact]
    public void ScopedRule_NamesTheSection()
    {
        var sentence = NotificationRuleDescriber.Describe(
            EmailTemplateTriggers.PagePublished, "guidance", "Page changed");

        Assert.Equal(
            "When a page under /guidance is published and the editor chooses to notify, email " +
            "everyone watching that page using the Page changed template.",
            sentence);
    }

    [Fact]
    public void MissingTemplate_FallsBackToTheKey()
    {
        var sentence = NotificationRuleDescriber.Describe(
            EmailTemplateTriggers.PagePublished, "", "no-such-template");

        Assert.Contains("no-such-template", sentence);
    }

    [Fact]
    public void ListJoined_EveryList_ReadsAsOneSentence()
    {
        var sentence = NotificationRuleDescriber.Describe(
            EmailTemplateTriggers.ListJoined, "", "List welcome");

        Assert.Equal(
            "When someone joins any mailing list, email that person once using the List welcome template.",
            sentence);
    }

    [Fact]
    public void ListJoined_OneList_NamesTheList()
    {
        var sentence = NotificationRuleDescriber.Describe(
            EmailTemplateTriggers.ListJoined, "", "List welcome",
            scopeListKey: "ks4-updates", listName: "Key stage 4 updates");

        Assert.Equal(
            "When someone joins the Key stage 4 updates mailing list, email that person once using the List welcome template.",
            sentence);
    }
}
