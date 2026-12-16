using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WidenRuleListKeyAndAddNotificationIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "scope_list_key",
                table: "notification_rules",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(64)",
                oldMaxLength: 64,
                oldDefaultValue: "");

            migrationBuilder.CreateIndex(
                name: "ix_notification_send_recipients_pending_created_at",
                table: "notification_send_recipients",
                column: "created_at_utc",
                filter: "status = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "ix_email_log_entries_client_reference",
                table: "email_log_entries",
                column: "client_reference");

            migrationBuilder.CreateIndex(
                name: "ix_email_log_entries_notify_message_id",
                table: "email_log_entries",
                column: "notify_message_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_notification_send_recipients_pending_created_at",
                table: "notification_send_recipients");

            migrationBuilder.DropIndex(
                name: "ix_email_log_entries_client_reference",
                table: "email_log_entries");

            migrationBuilder.DropIndex(
                name: "ix_email_log_entries_notify_message_id",
                table: "email_log_entries");

            migrationBuilder.AlterColumn<string>(
                name: "scope_list_key",
                table: "notification_rules",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(100)",
                oldMaxLength: 100,
                oldDefaultValue: "");
        }
    }
}
