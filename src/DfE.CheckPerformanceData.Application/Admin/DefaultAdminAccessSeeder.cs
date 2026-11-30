namespace DfE.CheckPerformanceData.Application.Admin;

// Populates the role-section-access grid (#931):
//   * Super Admin (cypmd_admin) gets every section, on every start.
//   * Content Admin, Ops Admin and Support Admin get DefaultGrants, on an empty database only.
// Grants that admins change on the Role settings page stay. The seeder never overwrites a row.
// The ApplyAdminRoleMatrix migration gave a populated database the same defaults one time.
public sealed class DefaultAdminAccessSeeder(IAdminSectionAccessRepository repository)
{
    public const string AdminRole = AdminRoles.SuperAdmin;
    public const string EditorRole = AdminRoles.ContentAdmin;

    // Every section reachable from the admin left-nav. Kept in sync with AdminNavKeys — anything
    // added there that should be grantable also needs to appear here so the settings page has a
    // row for it. Container-only groups (cms-admin, system-admin, rules-engine-group, messages-group)
    // are omitted because access to a group is implied by access to any of its children — with one
    // exception noted below.
    public static readonly IReadOnlyList<string> AllSections = new[]
    {
        "dashboard",
        "content-pages",
        "content-blocks",
        "home-banners",
        // CMS media library: managing the shared images that pages use.
        "media",
        "deleted-pages",
        "seed-sample-pages",
        "content-staging",
        "system-settings",
        "site-assets",
        "role-settings",
        "app-logs",
        "rules-config",
        "rules-engine",
        "rules-engine-queue",
        "zendesk-queue",
        "dead-letter-queue",
        "observability",
        "storage-browser",
        "transactions",
        "replay-submissions",
        // Window administration. The nav entries were always registered but no grant existed, so
        // FilterByAccess (which checks each tile's own Key) hid the whole group. manage-window also
        // gates the per-window requests page reached from the windows table.
        "window-admin",
        "new-window",
        "manage-window",
        // Data egress tile + the EgressController gate (AB#294553). The group container is omitted.
        "egress",
        // Runs history tile + the EgressRunsController gate (AB#294590).
        "egress-runs",
        // Audit log (AB#294592): the root tile's own gate.
        "audit-log",
        "reset-seed-data",
        "share-admin",
        "search-analytics",
        "messages-inbox",
        // Exception to the "container-only groups are omitted" rule above. The Test data
        // sub-group's controller uses this key as its [RequireAdminSection] gate so a single
        // admin grant covers every seeder page in the group. Without it a fresh-DB admin
        // would 404 on the group landing / seed-sample-search-data page.
        "test-data-group",
        // Own-key grant for the search-data seed tile so FilterByAccess (which checks each
        // tile's own Key when it has a Url) shows the tile in the sidebar for admins.
        "seed-sample-search-data",
        // #931: the windows list and the requests page, read only. Editing a window needs
        // manage-window.
        "view-window-requests",
        // #931: Search for a school (the impersonation page). It was checked in code before.
        "impersonation",
    };

    private static readonly string[] ContentAdminSections =
    [
        "dashboard",
        "content-pages",
        "content-blocks",
        "home-banners",
        "media",
        "deleted-pages",
        "content-staging",
        "search-analytics",
    ];

    /// <summary>
    /// The default grants for each admin role except Super Admin, from the "Who can see what"
    /// matrix in #931.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> DefaultGrants =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            [AdminRoles.ContentAdmin] = ContentAdminSections,
            [AdminRoles.OpsAdmin] =
            [
                .. ContentAdminSections,
                "messages-inbox",
                "dead-letter-queue",
                "view-window-requests",
                "egress",
                "egress-runs",
                "audit-log",
                "impersonation",
            ],
            [AdminRoles.SupportAdmin] = ["view-window-requests", "impersonation"],
        };

    public async Task SeedIfEmptyAsync()
    {
        var wasEmpty = !await repository.HasAnyAsync();

        // Admin is policy-locked to every section (see RoleSettingsController — the form save
        // always writes AllSections for the admin role, regardless of what was ticked). Top up
        // the DB on every startup so newly-added sections in AllSections become available to
        // admin without waiting for someone to re-save the role settings page.
        var grants = AllSections.Select(s => new RoleSectionAccessGrant(AdminRole, s)).ToList();

        // The other roles' defaults can be changed on the Role settings page. So write them on an
        // empty database only, and a later change stays.
        if (wasEmpty)
        {
            foreach (var (role, sections) in DefaultGrants)
                grants.AddRange(sections.Select(s => new RoleSectionAccessGrant(role, s)));
        }

        // Repository SeedAsync is idempotent — skips rows that already exist — so re-running
        // this on a populated DB only inserts the gaps.
        await repository.SeedAsync(grants, "system");
    }
}
