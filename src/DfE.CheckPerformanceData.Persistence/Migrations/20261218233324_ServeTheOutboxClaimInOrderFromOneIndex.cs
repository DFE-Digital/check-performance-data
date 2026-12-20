using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ServeTheOutboxClaimInOrderFromOneIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_notification_send_recipients_pending_created_at",
                table: "notification_send_recipients");

            migrationBuilder.CreateIndex(
                name: "ix_notification_send_recipients_in_flight_created_at",
                table: "notification_send_recipients",
                column: "created_at_utc",
                filter: "status IN ('Pending', 'Sending')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_notification_send_recipients_in_flight_created_at",
                table: "notification_send_recipients");

            migrationBuilder.CreateIndex(
                name: "ix_notification_send_recipients_pending_created_at",
                table: "notification_send_recipients",
                column: "created_at_utc",
                filter: "status = 'Pending'");
        }
    }
}
