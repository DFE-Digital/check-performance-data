using System.Globalization;
using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.Settings;

// Stable keys for the settings known to the application. Settings not declared here are
// rejected on save, so the settings form cannot be used to write arbitrary key/value rows.
public static class SettingKeys
{
    public const string CmsPageLength = "CMS:PageLength";
    public const string SearchDebugOn = "CMS:SearchDebugOn";
    public const string ShowDeleteAllButton = "CMS:ShowDeleteAllButton";

    public const string DlqFullPayloadEnabled = "Dlq:FullPayloadEnabled";
    public const string DlqAlertThreshold = "Dlq:AlertThreshold";
    public const string DlqAlertRecipients = "Dlq:AlertRecipients";
    public const string DlqAlertIntervalHours = "Dlq:AlertIntervalHours";
    public const string DlqRetentionDays = "Dlq:RetentionDays";

    public const string MetricsRetentionDays = "Metrics:RetentionDays";
    public const string MetricsRetentionIntervalMinutes = "Metrics:RetentionIntervalMinutes";

    public const string AppLogsRetentionDays = "AppLogs:RetentionDays";
    public const string AppLogsRetentionIntervalMinutes = "AppLogs:RetentionIntervalMinutes";

    public const string SearchAnalyticsSessionIdleMinutes = "SearchAnalytics:SessionIdleMinutes";
    public const string SearchAnalyticsSessionAbsoluteHours = "SearchAnalytics:SessionAbsoluteHours";
    public const string SearchAnalyticsShowSessionComment = "SearchAnalytics:ShowSessionComment";
    public const string SearchAnalyticsRetentionDays = "SearchAnalytics:RetentionDays";
    public const string SearchAnalyticsRetentionIntervalMinutes = "SearchAnalytics:RetentionIntervalMinutes";
    public const string SearchAnalyticsMessageRetentionDays = "SearchAnalytics:MessageRetentionDays";
    public const string SearchAnalyticsSeedSecondsPerEvent = "SearchAnalytics:SeedSecondsPerEvent";

    public const string HealthDepthAmber = "Health:DepthAmber";
    public const string HealthDepthRed = "Health:DepthRed";
    public const string HealthOldestAgeAmberSeconds = "Health:OldestAgeAmberSeconds";
    public const string HealthOldestAgeRedSeconds = "Health:OldestAgeRedSeconds";
    public const string HealthDlqRateRed = "Health:DlqRateRed";

    public const string DevToolsEnabled = "Dev:ToolsEnabled";
    public const string ZendeskUseFake = "Zendesk:UseFake";
    public const string EgressUseDevOutbox = "Egress:UseDevOutbox";
    public const string NotifyUseFake = "Notify:UseFake";
    public const string NotificationsMaxRecipientsPerSend = "Notifications:MaxRecipientsPerSend";
    public const string NotificationsSendsPerMinute = "Notifications:SendsPerMinute";
    public const string NotificationsEmailLogRetentionDays = "Notifications:EmailLogRetentionDays";
    public const string NotificationsSendRecipientRetentionDays = "Notifications:SendRecipientRetentionDays";
    public const string NotificationsHistoryRetentionDays = "Notifications:HistoryRetentionDays";
    public const string NotificationsLinkLifetimeMonths = "Notifications:LinkLifetimeMonths";
    public const string NotificationsUnconfirmedSignupPurgeEnabled = "Notifications:UnconfirmedSignupPurgeEnabled";
    public const string NotificationsDigestHour = "Notifications:DigestHour";
    public const string NotificationsDigestWeekday = "Notifications:DigestWeekday";
    public const string NotificationsUnconfirmedSignupPurgeDays = "Notifications:UnconfirmedSignupPurgeDays";

    // Site-wide CSS and JavaScript for the public pages. Edited on their own admin page rather
    // than the general settings list, because the values are large and need their own permission.
    public const string SiteCss = "SiteAssets:Css";
    public const string SiteJs = "SiteAssets:Js";
    public const string SiteCssEnabled = "SiteAssets:CssEnabled";
    public const string SiteJsEnabled = "SiteAssets:JsEnabled";
    public const string SiteCssSavedAt = "SiteAssets:CssSavedAt";
    public const string SiteJsSavedAt = "SiteAssets:JsSavedAt";
}

// The data type of a setting's value, used by the settings editor to choose how to render
// the field (text input for String/Int, checkbox for Bool) and how to interpret the post.
public enum SettingKind
{
    String,
    Int,
    Bool
}

// A setting the application understands: its key, an editor-facing description, the value
// used when nothing is stored, and its value kind. Defaults live in code so a fresh
// environment behaves correctly before anyone visits the settings page. Kind defaults to
// String so existing call sites stay valid. ManagedElsewhere marks a setting that has its own
// admin page and is therefore left off the general settings list (and refused by its save).
public sealed record SettingDefinition(
    string Key,
    string Description,
    string DefaultValue,
    SettingKind Kind = SettingKind.String,
    bool ManagedElsewhere = false);

// The single source of truth for which settings exist and their defaults.
public static class SettingDefinitions
{
    public static readonly IReadOnlyList<SettingDefinition> All =
    [
        new(SettingKeys.CmsPageLength,
            "Number of rows shown per page on paged lists.",
            "20",
            SettingKind.Int),
        new(SettingKeys.ShowDeleteAllButton,
            "Whether the content-staging page offers the Clear all CMS content button, which deletes " +
            "every page, content block and home page banner in this environment. Off by default, and unavailable in " +
            "production and on QA and preproduction whatever this is set to.",
            "false",
            SettingKind.Bool),
        new(SettingKeys.DlqFullPayloadEnabled,
            "Whether operators may view the full original payload of a dead-lettered message. Off by default.",
            "false",
            SettingKind.Bool),
        new(SettingKeys.DlqAlertThreshold,
            "An email alert is sent to the configured recipients when the dead-letter queue holds more messages than this.",
            "10",
            SettingKind.Int),
        new(SettingKeys.DlqAlertRecipients,
            "Comma-separated email addresses that get the dead-letter queue alert. While this is empty, no alert is sent.",
            "",
            SettingKind.String),
        new(SettingKeys.DlqAlertIntervalHours,
            "Least number of hours between alert emails while the dead-letter queue stays above the alert threshold. The value is limited to between 1 and 720.",
            "24",
            SettingKind.Int),
        new(SettingKeys.DlqRetentionDays,
            "Number of days a dead-lettered message is retained before it is purged. The admin-action audit trail is kept independently.",
            "90",
            SettingKind.Int),
        new(SettingKeys.MetricsRetentionDays,
            "Number of days a queue metrics event row is retained before it is purged.",
            "30",
            SettingKind.Int),
        new(SettingKeys.MetricsRetentionIntervalMinutes,
            "How often, in minutes, the metrics retention job runs to purge expired event rows.",
            "60",
            SettingKind.Int),
        new(SettingKeys.AppLogsRetentionDays,
            "Number of days an application log entry is kept before it is purged. The value is limited to between 1 and 90 days.",
            "14",
            SettingKind.Int),
        new(SettingKeys.AppLogsRetentionIntervalMinutes,
            "How often, in minutes, the application log retention job runs to purge expired entries. A value above 1440 (one day) is treated as 1440.",
            "60",
            SettingKind.Int),
        new(SettingKeys.HealthDepthAmber,
            "Queue depth at which the health strip turns amber (backing up).",
            "25",
            SettingKind.Int),
        new(SettingKeys.HealthDepthRed,
            "Queue depth at which the health strip turns red (needs attention).",
            "100",
            SettingKind.Int),
        new(SettingKeys.HealthOldestAgeAmberSeconds,
            "Age in seconds of the oldest waiting message at which the health strip turns amber.",
            "120",
            SettingKind.Int),
        new(SettingKeys.HealthOldestAgeRedSeconds,
            "Age in seconds of the oldest waiting message at which the health strip turns red (a stall).",
            "600",
            SettingKind.Int),
        new(SettingKeys.HealthDlqRateRed,
            "Dead-letter queue count at which the health strip turns red (the dead-letter queue is rising).",
            "5",
            SettingKind.Int),
        // Notify:UseFake is deliberately NOT declared here. The fake/real choice is made once at
        // composition time from IConfiguration (NotifyServiceRegistration.ShouldUseFake), so a
        // control on this screen would save, redisplay and change nothing — the same reasoning as
        // SearchAnalytics:SessionIdleMinutes above. SettingKeys.NotifyUseFake is kept: the
        // registration still reads that key name from configuration.
        new(SettingKeys.SearchDebugOn,
            "When true, per-hit rank breakdowns and per-exclusion filter breadcrumbs are logged at Info level and the /search page renders the internal rank as an HTML comment. Editors and ops use it to debug why a page didn't appear. Off by default.",
            "false",
            SettingKind.Bool),
        // SearchAnalytics:SessionIdleMinutes is deliberately NOT declared here. It is
        // applied to SessionOptions when the request pipeline is built and the framework
        // reads it once, so nothing can honour a stored value per request. Listing it as
        // editable produced a control that saved and redisplayed but changed nothing —
        // configure it in appsettings instead.
        new(SettingKeys.SearchAnalyticsSessionAbsoluteHours,
            "The maximum lifetime of a session even under continuous activity. A replayed cookie past this limit gets a fresh session id. Hard max 168 h (1 week) enforced in code.",
            "24",
            SettingKind.Int),
        new(SettingKeys.SearchAnalyticsShowSessionComment,
            "Emit an HTML comment with the ASP.NET session id at the tail of every text/html response for support diagnosis. Turn off only in hostile environments where visible session ids are unacceptable.",
            "true",
            SettingKind.Bool),
        new(SettingKeys.SearchAnalyticsRetentionDays,
            "Number of days a search-events row is retained before it is purged by the nightly job. Hard-max 365 days is enforced in code.",
            "90",
            SettingKind.Int),
        new(SettingKeys.SearchAnalyticsRetentionIntervalMinutes,
            "How often, in minutes, the search-analytics retention job runs to purge expired rows.",
            "60",
            SettingKind.Int),
        new(SettingKeys.SearchAnalyticsMessageRetentionDays,
            "Number of days a search-messages row (user feedback message) is retained before it is purged. Longer than the events window because support cases often reference weeks-old sessions. Hard-max 730 days is enforced in code.",
            "365",
            SettingKind.Int),
        new(SettingKeys.SearchAnalyticsSeedSecondsPerEvent,
            "Per-event throughput estimate (seconds) used to render the initial ETA on the dev-only Seed sample search data modal. Updated with an EMA blend after each non-cancelled seed so it converges on the actual host's throughput. Default is deliberately high so first-run estimates look conservative rather than optimistic.",
            "0.1",
            SettingKind.String),
        new(SettingKeys.NotificationsMaxRecipientsPerSend,
            "The most people a single notification may email without the sender ticking an explicit confirmation. A larger send is refused until they do, and is logged.",
            "5000",
            SettingKind.Int),
        new(SettingKeys.NotificationsSendsPerMinute,
            "Most emails the notification worker hands to GOV.UK Notify in any 60 seconds, across all workers. Notify allows 3,000 a minute for the whole service, and sign-up confirmations share it.",
            "600",
            SettingKind.Int),
        new(SettingKeys.NotificationsEmailLogRetentionDays,
            "Number of days a row in the email log is kept before it is deleted. The log holds recipient addresses and the full content of each email. The least it can be is 1. The privacy notice states this period, so update the notice if you change it.",
            "90",
            SettingKind.Int),
        new(SettingKeys.NotificationsSendRecipientRetentionDays,
            "Number of days after a notification send finishes that the service keeps a row for each person it emailed. The send history and statistics read these rows. The send itself stays until Notifications:HistoryRetentionDays. The least it can be is 30. The privacy notice states this period, so update the notice if you change it.",
            "400",
            SettingKind.Int),
        new(SettingKeys.NotificationsHistoryRetentionDays,
            "Number of days after a notification send finishes that the service keeps its record (subject, date and recipient count), and the number of days it keeps each sign-up and unsubscribe event. The send history and statistics read these records. A send record stays while it has a row for any person. The least it can be is 400.",
            "730",
            SettingKind.Int),
        new(SettingKeys.NotificationsLinkLifetimeMonths,
            "Number of months the unsubscribe and preferences links in a sent email keep working. A link in an older email then shows a page that says it has expired. Use a whole number from 1 to 120. Applies to links in emails sent after the change.",
            "12",
            SettingKind.Int),
        new(SettingKeys.NotificationsDigestHour,
            "The hour of the day, in UK time, at which the service queues the daily and weekly summary emails. Use a whole number from 0 to 23. The settings page refuses any other value.",
            DigestSchedule.DefaultHour.ToString(CultureInfo.InvariantCulture),
            SettingKind.Int),
        new(SettingKeys.NotificationsDigestWeekday,
            "The day of the week on which the service queues the weekly summary emails: 1 is Monday and 7 is Sunday. The settings page refuses any other value.",
            DigestSchedule.DefaultWeekday.ToString(CultureInfo.InvariantCulture),
            SettingKind.Int),
        new(SettingKeys.NotificationsUnconfirmedSignupPurgeEnabled,
            "Whether sign-ups and page follows that nobody confirmed are deleted automatically. Edited under Email settings.",
            "true",
            SettingKind.Bool,
            ManagedElsewhere: true),
        new(SettingKeys.NotificationsUnconfirmedSignupPurgeDays,
            "Number of days to wait before an unconfirmed sign-up is deleted. Edited under Email settings. The privacy notice states this period, so update the notice if you change it.",
            "7",
            SettingKind.Int,
            ManagedElsewhere: true),
        new(SettingKeys.SiteCss,
            "Custom CSS served to every public page. Edited under Site CSS and JavaScript.",
            "",
            SettingKind.String,
            ManagedElsewhere: true),
        new(SettingKeys.SiteJs,
            "Custom JavaScript served to every public page. Edited under Site CSS and JavaScript.",
            "",
            SettingKind.String,
            ManagedElsewhere: true),
        new(SettingKeys.SiteCssEnabled,
            "Whether the custom CSS is served. Edited under Site CSS and JavaScript.",
            "true",
            SettingKind.Bool,
            ManagedElsewhere: true),
        new(SettingKeys.SiteJsEnabled,
            "Whether the custom JavaScript is served. Edited under Site CSS and JavaScript.",
            "true",
            SettingKind.Bool,
            ManagedElsewhere: true),
        new(SettingKeys.SiteCssSavedAt,
            "When the custom CSS was last saved (UTC, yyyyMMddHHmmss). Set automatically.",
            "",
            SettingKind.String,
            ManagedElsewhere: true),
        new(SettingKeys.SiteJsSavedAt,
            "When the custom JavaScript was last saved (UTC, yyyyMMddHHmmss). Set automatically.",
            "",
            SettingKind.String,
            ManagedElsewhere: true)
    ];

    public static SettingDefinition? Find(string key) =>
        All.FirstOrDefault(d => d.Key == key);
}

// A known setting paired with its effective value for display on the settings page.
// IsDefault is true when no value is stored and the code default is being used.
public sealed record SettingViewItem(
    string Key,
    string Description,
    string Value,
    string DefaultValue,
    bool IsDefault,
    SettingKind Kind = SettingKind.String,
    bool ManagedElsewhere = false);
