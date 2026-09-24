using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDeliveryStatusReconciliation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_notification_send_recipients_subscriber_id",
                table: "notification_send_recipients");

            migrationBuilder.AddColumn<DateTime>(
                name: "suppression_cleared_at_utc",
                table: "subscribers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "delivery_next_check_at_utc",
                table: "notification_sends",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "delivery_reconciled_at_utc",
                table: "notification_sends",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "delivery_status_at_utc",
                table: "notification_send_recipients",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_notification_sends_delivery_due",
                table: "notification_sends",
                column: "delivery_next_check_at_utc",
                filter: "delivery_reconciled_at_utc IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_notification_send_recipients_subscriber_sent",
                table: "notification_send_recipients",
                columns: new[] { "subscriber_id", "sent_at_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_notification_sends_delivery_due",
                table: "notification_sends");

            migrationBuilder.DropIndex(
                name: "ix_notification_send_recipients_subscriber_sent",
                table: "notification_send_recipients");

            migrationBuilder.DropColumn(
                name: "suppression_cleared_at_utc",
                table: "subscribers");

            migrationBuilder.DropColumn(
                name: "delivery_next_check_at_utc",
                table: "notification_sends");

            migrationBuilder.DropColumn(
                name: "delivery_reconciled_at_utc",
                table: "notification_sends");

            migrationBuilder.DropColumn(
                name: "delivery_status_at_utc",
                table: "notification_send_recipients");

            migrationBuilder.CreateIndex(
                name: "IX_notification_send_recipients_subscriber_id",
                table: "notification_send_recipients",
                column: "subscriber_id");
        }
    }
}
