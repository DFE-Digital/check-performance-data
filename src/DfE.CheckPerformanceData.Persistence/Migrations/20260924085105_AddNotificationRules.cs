using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNotificationRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "rule_key",
                table: "notification_sends",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "notification_rules",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    trigger = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    scope_path_prefix = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false, defaultValue: ""),
                    email_template_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    audience = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_notification_rules", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_notification_rules_trigger_enabled",
                table: "notification_rules",
                columns: new[] { "trigger", "is_enabled" });

            migrationBuilder.CreateIndex(
                name: "ux_notification_rules_enabled_scope",
                table: "notification_rules",
                columns: new[] { "trigger", "scope_path_prefix" },
                unique: true,
                filter: "is_enabled");

            migrationBuilder.CreateIndex(
                name: "ux_notification_rules_key",
                table: "notification_rules",
                column: "key",
                unique: true);

            // The rule that reproduces the behaviour before rules existed: every page may notify
            // its watchers with the page-change template. Seeded here rather than at startup so an
            // administrator who deletes it is not overruled on the next deployment.
            migrationBuilder.Sql("""
                INSERT INTO notification_rules
                    (id, key, name, trigger, scope_path_prefix, email_template_key, audience, is_enabled,
                     created_at_utc, created_by, updated_at_utc, updated_by)
                VALUES
                    ('7c3d9dc0-3d7a-4158-a497-d1d05172b81c', 'page-change', 'Page change', 'PagePublished', '', 'page-changed',
                     'PageWatchers', true, now() at time zone 'utc', 'system', now() at time zone 'utc', 'system')
                ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "notification_rules");

            migrationBuilder.DropColumn(
                name: "rule_key",
                table: "notification_sends");
        }
    }
}
