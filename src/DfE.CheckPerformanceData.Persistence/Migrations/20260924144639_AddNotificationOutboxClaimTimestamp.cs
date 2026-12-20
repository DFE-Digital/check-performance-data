using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNotificationOutboxClaimTimestamp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "claimed_at_utc",
                table: "notification_send_recipients",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_notification_send_recipients_claimed_at_utc",
                table: "notification_send_recipients",
                column: "claimed_at_utc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_notification_send_recipients_claimed_at_utc",
                table: "notification_send_recipients");

            migrationBuilder.DropColumn(
                name: "claimed_at_utc",
                table: "notification_send_recipients");
        }
    }
}
