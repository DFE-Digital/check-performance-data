using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEmailLog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "email_log_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    template_key = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    recipient = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    subject = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    template_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    personalisation = table.Column<string>(type: "jsonb", nullable: false),
                    client_reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    unsubscribe_url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    outcome_detail = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    notify_message_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    resent_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    resent_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_email_log_entries", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_email_log_entries_created_at_utc",
                table: "email_log_entries",
                column: "created_at_utc",
                descending: new bool[0]);

            migrationBuilder.CreateIndex(
                name: "ix_email_log_entries_outcome_created_at_utc",
                table: "email_log_entries",
                columns: new[] { "outcome", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_email_log_entries_recipient",
                table: "email_log_entries",
                column: "recipient");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "email_log_entries");
        }
    }
}
