using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GrantEmailLogManageSection : Migration
    {
        // The role name and section key, as DefaultAdminAccessSeeder writes them. A migration keeps
        // its own copy: it must not change when the code changes later.
        private const string AdminRole = "cypmd_admin";
        private const string ManageSection = "email-log-manage";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Resend and delete on the email log now need "email-log-manage" as well as
            // "email-log". This gives it to the admin role, once, on a database that already has
            // grants. Editors and other roles are not given it. A new database has no grants yet,
            // so nothing is added there and the seeder writes the full defaults.
            migrationBuilder.Sql($"""
                INSERT INTO "AdminSectionAccesses" ("RoleName", "SectionKey", "CreatedAt", "CreatedBy")
                SELECT '{AdminRole}', '{ManageSection}', now(), 'system'
                WHERE EXISTS (SELECT 1 FROM "AdminSectionAccesses")
                  AND NOT EXISTS (
                      SELECT 1 FROM "AdminSectionAccesses"
                      WHERE "RoleName" = '{AdminRole}' AND "SectionKey" = '{ManageSection}');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to undo. A grant cannot be told apart from one that an admin ticked by hand,
            // so a rollback leaves the grants as they are.
        }
    }
}
