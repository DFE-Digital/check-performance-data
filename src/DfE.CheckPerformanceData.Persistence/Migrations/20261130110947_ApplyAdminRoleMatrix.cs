using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ApplyAdminRoleMatrix : Migration
    {
        // #931: the "Who can see what" matrix for Content Admin, Ops Admin and Support Admin.
        // A migration keeps its own copy of the role names and section keys. It must not change
        // when DefaultAdminAccessSeeder changes later.
        private const string ContentAdmin = "cypmd_content_access_user";
        private const string OpsAdmin = "cypmd_ops_admin";
        private const string SupportAdmin = "cypmd_support_admin";

        // The Role settings page writes this marker for each role, so the role keeps its column.
        private const string RegisteredMarker = "__registered__";

        private static readonly string[] ContentAdminSections =
        [
            "dashboard", "content-pages", "content-blocks", "home-banners", "media", "deleted-pages",
            "content-staging", "search-analytics",
        ];

        private static readonly string[] OpsAdminSections =
        [
            .. ContentAdminSections,
            "messages-inbox", "dead-letter-queue", "view-window-requests", "egress", "egress-runs",
            "audit-log", "impersonation",
        ];

        private static readonly string[] SupportAdminSections = ["view-window-requests", "impersonation"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // A new database has no grants. Nothing changes there, so the start-up seeder finds the
            // table empty and writes the defaults. Each statement checks for this.
            //
            // A populated database had the old editor defaults for Content Admin. Replace them with
            // the matrix, one time. The role keeps its marker row. Super Admin is not changed here:
            // the seeder gives it every section on each start.
            migrationBuilder.Sql($"""
                DELETE FROM "AdminSectionAccesses"
                WHERE "RoleName" = '{ContentAdmin}' AND "SectionKey" <> '{RegisteredMarker}';
                """);

            Grant(migrationBuilder, ContentAdmin, ContentAdminSections);
            Grant(migrationBuilder, OpsAdmin, OpsAdminSections);
            Grant(migrationBuilder, SupportAdmin, SupportAdminSections);
        }

        // Adds each grant that the role does not have yet, on a database that has grants.
        private static void Grant(MigrationBuilder migrationBuilder, string role, IEnumerable<string> sections)
        {
            foreach (var section in sections)
            {
                migrationBuilder.Sql($"""
                    INSERT INTO "AdminSectionAccesses" ("RoleName", "SectionKey", "CreatedAt", "CreatedBy")
                    SELECT '{role}', '{section}', now(), 'system'
                    WHERE EXISTS (SELECT 1 FROM "AdminSectionAccesses")
                      AND NOT EXISTS (
                          SELECT 1 FROM "AdminSectionAccesses"
                          WHERE "RoleName" = '{role}' AND "SectionKey" = '{section}');
                    """);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to undo. A grant cannot be told apart from one that an admin ticked by hand,
            // so a rollback leaves the grants as they are.
        }
    }
}
