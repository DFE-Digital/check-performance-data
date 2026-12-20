using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNotificationSendPageVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "page_node_version_id",
                table: "notification_sends",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_notification_sends_page_node_version_announced",
                table: "notification_sends",
                column: "page_node_version_id",
                unique: true,
                filter: "page_node_version_id IS NOT NULL AND cancelled_at_utc IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_notification_sends_page_node_version_announced",
                table: "notification_sends");

            migrationBuilder.DropColumn(
                name: "page_node_version_id",
                table: "notification_sends");
        }
    }
}
