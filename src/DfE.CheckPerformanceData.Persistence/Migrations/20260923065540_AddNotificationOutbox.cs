using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNotificationOutbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "notification_sends",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    page_node_id = table.Column<Guid>(type: "uuid", nullable: true),
                    email_template_version_id = table.Column<Guid>(type: "uuid", nullable: true),
                    subject = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    recipient_count = table.Column<int>(type: "integer", nullable: false),
                    cancelled_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    cancelled_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    completed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_notification_sends", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "notification_send_recipients",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    notification_send_id = table.Column<Guid>(type: "uuid", nullable: false),
                    subscriber_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    skip_reason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    notify_message_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    delivery_status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    last_error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    next_attempt_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    sent_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_notification_send_recipients", x => x.id);
                    table.ForeignKey(
                        name: "fk_notification_send_recipients_sends",
                        column: x => x.notification_send_id,
                        principalTable: "notification_sends",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_notification_send_recipients_subscribers",
                        column: x => x.subscriber_id,
                        principalTable: "subscribers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_notification_send_recipients_claimable",
                table: "notification_send_recipients",
                columns: new[] { "status", "next_attempt_at_utc" },
                filter: "status = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "ix_notification_send_recipients_notify_message_id",
                table: "notification_send_recipients",
                column: "notify_message_id");

            migrationBuilder.CreateIndex(
                name: "IX_notification_send_recipients_subscriber_id",
                table: "notification_send_recipients",
                column: "subscriber_id");

            migrationBuilder.CreateIndex(
                name: "ux_notification_send_recipients_send_subscriber",
                table: "notification_send_recipients",
                columns: new[] { "notification_send_id", "subscriber_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_notification_sends_created_at_utc",
                table: "notification_sends",
                column: "created_at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_notification_sends_page_node_id",
                table: "notification_sends",
                column: "page_node_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "notification_send_recipients");

            migrationBuilder.DropTable(
                name: "notification_sends");
        }
    }
}
