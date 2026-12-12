using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GrantNotificationSendSections : Migration
    {
        // The role name and section keys, as DefaultAdminAccessSeeder writes them. A migration
        // keeps its own copy: it must not change when the code changes later.
        private const string EditorRole = "cypmd_content_access_user";
        private static readonly string[] SendSections = ["notification-send", "notification-sends", "notification-stats"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // A database made before the notification send pages has editor grants but none of
            // these keys, and the seeder gives the editor its defaults only on an empty table. So
            // this gives the three keys to the editor role, once: EF runs a migration one time
            // only. An admin who removes a grant later keeps that change. The admin role is not
            // touched, because the seeder tops it up on every start.
            //
            // A new database has no grants yet. Nothing is added there, so the seeder still finds
            // the table empty and writes the full defaults.
            foreach (var section in SendSections)
            {
                migrationBuilder.Sql($"""
                    INSERT INTO "AdminSectionAccesses" ("RoleName", "SectionKey", "CreatedAt", "CreatedBy")
                    SELECT '{EditorRole}', '{section}', now(), 'system'
                    WHERE EXISTS (SELECT 1 FROM "AdminSectionAccesses")
                      AND NOT EXISTS (
                          SELECT 1 FROM "AdminSectionAccesses"
                          WHERE "RoleName" = '{EditorRole}' AND "SectionKey" = '{section}');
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
