namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>Who a rule's emails go to. Only one audience exists today — a page's watchers.</summary>
public static class NotificationRuleAudiences
{
    public const string PageWatchers = "PageWatchers";

    /// <summary>The one person whose own action fired the rule, such as the person who joined a list.</summary>
    public const string TriggeringSubscriber = "TriggeringSubscriber";
}
