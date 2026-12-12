using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOutboxServicePause : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "outbox_paused_until_utc",
                table: "notify_service_settings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "first_failed_at_utc",
                table: "notification_send_recipients",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.UpdateData(
                table: "notify_service_settings",
                keyColumn: "id",
                keyValue: (short)1,
                column: "outbox_paused_until_utc",
                value: null);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "outbox_paused_until_utc",
                table: "notify_service_settings");

            migrationBuilder.DropColumn(
                name: "first_failed_at_utc",
                table: "notification_send_recipients");
        }
    }
}
