using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPageDigests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "notification_digest_items",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    notification_send_id = table.Column<Guid>(type: "uuid", nullable: false),
                    page_subscription_id = table.Column<Guid>(type: "uuid", nullable: false),
                    digest_recipient_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_notification_digest_items", x => x.id);
                    table.ForeignKey(
                        name: "fk_notification_digest_items_page_subscriptions",
                        column: x => x.page_subscription_id,
                        principalTable: "page_subscriptions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_notification_digest_items_recipients",
                        column: x => x.digest_recipient_id,
                        principalTable: "notification_send_recipients",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_notification_digest_items_sends",
                        column: x => x.notification_send_id,
                        principalTable: "notification_sends",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "notification_digest_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    cadence = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    period_date = table.Column<DateOnly>(type: "date", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    notification_send_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_notification_digest_runs", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_notification_digest_items_digest_recipient_id",
                table: "notification_digest_items",
                column: "digest_recipient_id");

            migrationBuilder.CreateIndex(
                name: "ix_notification_digest_items_ungathered",
                table: "notification_digest_items",
                column: "notification_send_id",
                filter: "digest_recipient_id IS NULL");

            migrationBuilder.CreateIndex(
                name: "ux_notification_digest_items_subscription_send",
                table: "notification_digest_items",
                columns: new[] { "page_subscription_id", "notification_send_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_notification_digest_runs_cadence_period",
                table: "notification_digest_runs",
                columns: new[] { "cadence", "period_date" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "notification_digest_items");

            migrationBuilder.DropTable(
                name: "notification_digest_runs");
        }
    }
}
