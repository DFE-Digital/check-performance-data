using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddListJoinedRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_notification_rules_enabled_scope",
                table: "notification_rules");

            migrationBuilder.AddColumn<Guid>(
                name: "mailing_list_id",
                table: "notification_sends",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "scope_list_key",
                table: "notification_rules",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateIndex(
                name: "ux_notification_rules_enabled_scope",
                table: "notification_rules",
                columns: new[] { "trigger", "scope_path_prefix", "scope_list_key" },
                unique: true,
                filter: "is_enabled");

            // The welcome rule, off until an administrator turns it on, covering every list. Seeded
            // here so an administrator who deletes it is not overruled on the next deployment.
            migrationBuilder.Sql("""
                INSERT INTO notification_rules
                    (id, key, name, trigger, scope_path_prefix, scope_list_key, email_template_key, audience,
                     is_enabled, created_at_utc, created_by, updated_at_utc, updated_by)
                VALUES
                    ('5b1f2c7e-8d34-4a9b-9e61-3c0a7d52f4b8', 'list-welcome', 'List welcome', 'ListJoined', '', '',
                     'list-welcome', 'TriggeringSubscriber', false, now() at time zone 'utc', 'system',
                     now() at time zone 'utc', 'system')
                ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM notification_rules WHERE trigger = 'ListJoined';");

            migrationBuilder.DropIndex(
                name: "ux_notification_rules_enabled_scope",
                table: "notification_rules");

            migrationBuilder.DropColumn(
                name: "mailing_list_id",
                table: "notification_sends");

            migrationBuilder.DropColumn(
                name: "scope_list_key",
                table: "notification_rules");

            migrationBuilder.CreateIndex(
                name: "ux_notification_rules_enabled_scope",
                table: "notification_rules",
                columns: new[] { "trigger", "scope_path_prefix" },
                unique: true,
                filter: "is_enabled");
        }
    }
}
