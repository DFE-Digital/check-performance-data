namespace DfE.CheckPerformanceData.Web.Admin.Nav;

// Stable identifiers for admin nav entries. Group entries use CmsAdmin / SystemAdmin
// as their Key (with ParentKey = null). Tile entries reference one of those values
// via their ParentKey so the controller can resolve children at render time without
// string-typing the relationship.
public static class AdminNavKeys
{
    public const string Dashboard = "dashboard";
    public const string CmsAdmin = "cms-admin";
    public const string SystemAdmin = "system-admin";
    public const string ContentStaging = "content-staging";
    public const string ContentPages = "content-pages";
    public const string ContentBlocks = "content-blocks";
    // Start-page notification banners (#566). Gates HomeBannersController; in
    // DefaultAdminAccessSeeder.AllSections and in the editor defaults.
    public const string HomeBanners = "home-banners";
    // CMS media library. Gates managing the library; in DefaultAdminAccessSeeder.AllSections and in
    // the editor defaults, beside content-pages.
    public const string Media = "media";
    public const string DeletedPages = "deleted-pages";
    public const string SeedSamplePages = "seed-sample-pages";
    public const string SystemSettings = "system-settings";
    public const string SiteAssets = "site-assets";
    public const string RoleSettings = "role-settings";
    public const string RulesConfig = "rules-config";
    public const string AppLogs = "app-logs";

    public const string RulesEngineGroup = "rules-engine-group";
    public const string RulesEngine = "rules-engine";
    public const string RulesEngineQueue = "rules-engine-queue";
    public const string ZendeskQueue = "zendesk-queue";
    public const string DeadLetterQueue = "dead-letter-queue";
    public const string Observability = "observability";
    public const string Transactions = "transactions";
    public const string ReplaySubmissions = "replay-submissions";

    public const string DangerZone = "danger-zone";
    public const string ResetSeedData = "reset-seed-data";
    public const string StorageBrowser = "storage-browser";

    // Wallboard / share-token management. No sidebar nav entry today — the surface is reached
    // from the observability dashboard — but the key exists so the section can be gated through
    // the AdminSectionAccess grid alongside every other admin surface.
    public const string ShareAdmin = "share-admin";

    // Window administration. All three are in DefaultAdminAccessSeeder.AllSections: FilterByAccess
    // checks each tile's own Key, so without a grant the entry stays invisible in the sidebar.
    // Only ManageWindow has a nav entry now (a top-level link); WindowAdmin no longer names a
    // group and NewWindow gates the create steps only. ManageWindow additionally gates the
    // per-window requests page (AdminRequestsController), which is reached from that table.
    public const string WindowAdmin = "window-admin";
    public const string NewWindow = "new-window";
    public const string ManageWindow = "manage-window";

    // Search-analytics admin surface. Downstream plans hang [RequireAdminSection] off
    // this const, so the seeder MUST have a matching entry in AllSections or the gate
    // returns 404 on a fresh DB.
    public const string SearchAnalytics = "search-analytics";
    public const string MessagesInbox = "messages-inbox";

    // The stored Contact us messages. They hold personal data, so the section has its own grant.
    public const string ContactMessages = "contact-messages";

    // Top-level container that groups every incoming-message surface: the search-feedback
    // inbox and the dead-letter queue. Group entries carry no [RequireAdminSection] gate
    // themselves — access to the group is implied by access to at least one child, so this
    // key is intentionally absent from DefaultAdminAccessSeeder.AllSections.
    public const string MessagesGroup = "messages-group";

    // Sub-group nested under System administration. Holds the two "populate the local
    // database with plausible content" tiles — Seed sample CMS pages and Seed sample
    // search data. Unlike the CMS / System containers, this key IS in
    // DefaultAdminAccessSeeder.AllSections so the TestDataController class-level
    // [RequireAdminSection] gate has a matching grant on a fresh DB.
    public const string TestDataGroup = "test-data-group";

    // Live admin nav tile under the Test data group. Renders the seed-sample-search-data
    // form + POST action for pumping plausible search events + feedback messages into the
    // sink so the search-analytics dashboard has something to show during demos.
    public const string SeedSampleSearchData = "seed-sample-search-data";

    // Data egress to LDS (AB#294553). EgressGroup is a container (not in AllSections); Egress is
    // the tile's own key and the [RequireAdminSection] gate on EgressController, so it IS in
    // DefaultAdminAccessSeeder.AllSections.
    public const string EgressGroup = "egress-group";
    public const string Egress = "egress";

    // Runs history tile + the EgressRunsController gate (AB#294590). Its own key because the
    // sidebar filters each tile by the tile's own key; also in DefaultAdminAccessSeeder.AllSections.
    public const string EgressRuns = "egress-runs";

    // Audit log (AB#294592): a root tile with a URL and no children (like Dashboard) and the
    // AuditLogController gate. Its own key because the sidebar filters each tile by the tile's own
    // key; also in DefaultAdminAccessSeeder.AllSections.
    public const string AuditLog = "audit-log";

    // ── Notifications & mailing lists ────────────────────────────────────────
    //
    // Fourteen grantable keys plus one container. The matrix is role x section with membership
    // as the only state — there is no access level and no per-user grant — so finer
    // granularity can only be expressed as more keys. Two shapes already in use here are
    // reused rather than invented: a class key ANDed with an action key (content-pages +
    // seed-sample-pages), and a capability key with no tile at all (share-admin).
    //
    // Every one of these MUST also appear as a literal in DefaultAdminAccessSeeder.AllSections.
    // A key missing from that list has no row in the roles grid, cannot ever be ticked, and
    // 404s for everyone including administrators — permanently.

    /// <summary>Container for the notification surfaces. Not gated and not grantable: access to a
    /// group is implied by access to any child, exactly as with the CMS and System containers.</summary>
    public const string NotificationsGroup = "notifications-group";

    /// <summary>Class gate on the email template CMS.</summary>
    public const string NotificationTemplates = "notification-templates";

    /// <summary>ANDed with NotificationTemplates. Separates "may draft an email" from "may make it
    /// the one that actually gets sent", which is the step with the audience on the other side.</summary>
    public const string NotificationTemplatePublish = "notification-template-publish";

    /// <summary>ANDed with NotificationTemplates. Gates sending a test to a typed address — the
    /// nearest thing in the codebase to a mail relay. Sending to yourself needs only the class key.</summary>
    public const string NotificationTemplateTestSend = "notification-template-test-send";

    /// <summary>Class gate on mailing-list management.</summary>
    public const string MailingLists = "mailing-lists";

    /// <summary>ANDed with MailingLists. Its own key because an export takes personal data out of
    /// the service, which is a different act from looking at a membership count.</summary>
    public const string MailingListExport = "mailing-list-export";

    /// <summary>Class gate on the rules that decide what gets sent and why.</summary>
    public const string NotificationRules = "notification-rules";

    /// <summary>Capability key with no tile: may press "Publish and notify". Seeded to editors,
    /// because the person publishing a page is the person who knows whether the change is worth an
    /// email. The value is that it CAN be withheld without a deployment, not that it is.</summary>
    public const string NotificationSend = "notification-send";

    /// <summary>Class gate on the send history.</summary>
    public const string NotificationSends = "notification-sends";

    /// <summary>Class gate on the notification statistics dashboard.</summary>
    public const string NotificationStats = "notification-stats";

    /// <summary>Class gate on the whole Email settings area: the GOV.UK Notify key, the two ids
    /// and the sending switch.</summary>
    public const string NotificationSettings = "notification-settings";

    /// <summary>ANDed with NotificationSettings. Gates the admin test-email form, which can send
    /// arbitrary text to arbitrary addresses — a more capable relay than a template test, so it
    /// can be withheld without a deployment.</summary>
    public const string NotificationTestEmail = "notification-test-email";

    /// <summary>Class gate on the subscriber search, the person page, and turning emails to an
    /// address off or on. Its own key rather than reuse of MailingLists: a person page spans send
    /// history and page follows, which is broader than list membership.</summary>
    public const string Subscribers = "subscribers";

    /// <summary>ANDed with Subscribers. Gates erasing a person's data, an irreversible act, so it
    /// can be held separately from the ordinary search-and-view grant.</summary>
    public const string SubscriberErase = "subscriber-erase";

    /// <summary>Class gate on the Pages screens under Notifications. Every action is also gated by Subscribers, because the lists show addresses.</summary>
    public const string PageFollowers = "page-followers";

    /// <summary>Class gate on the email log: every email the service has tried to send by any
    /// route, whether it went or not, with resend and delete. Its own key rather than reuse of
    /// NotificationSends: the log holds full addresses and journey emails to schools, which is
    /// more than the send history shows, so it is admin-only by default.</summary>
    public const string EmailLog = "email-log";

    /// <summary>Resend and delete on the email log, with their confirmation pages. Held in
    /// addition to EmailLog, which alone lets a person read the log. Administrators only by
    /// default.</summary>
    public const string EmailLogManage = "email-log-manage";
}
