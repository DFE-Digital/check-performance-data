using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNotificationSettleIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_notification_sends_incomplete",
                table: "notification_sends",
                column: "id",
                filter: "completed_at_utc IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_notification_sends_stopped",
                table: "notification_sends",
                column: "id",
                filter: "cancelled_at_utc IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_notification_send_recipients_in_flight",
                table: "notification_send_recipients",
                column: "notification_send_id",
                filter: "status IN ('Pending', 'Sending')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_notification_sends_incomplete",
                table: "notification_sends");

            migrationBuilder.DropIndex(
                name: "ix_notification_sends_stopped",
                table: "notification_sends");

            migrationBuilder.DropIndex(
                name: "ix_notification_send_recipients_in_flight",
                table: "notification_send_recipients");
        }
    }
}
