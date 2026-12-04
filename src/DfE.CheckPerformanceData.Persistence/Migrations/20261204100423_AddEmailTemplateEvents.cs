using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEmailTemplateEvents : Migration
    {
        /// <summary>Gives every template that has no history yet a Created entry, and an Archived
        /// entry when it is already archived. Safe to run twice.</summary>
        public const string BackfillSql = @"
INSERT INTO email_template_events (id, email_template_id, occurred_at_utc, actor, action, detail)
SELECT gen_random_uuid(), t.id, t.created_at_utc, t.created_by, 'Created', NULL
FROM email_templates t
WHERE NOT EXISTS (SELECT 1 FROM email_template_events e WHERE e.email_template_id = t.id AND e.action = 'Created');

INSERT INTO email_template_events (id, email_template_id, occurred_at_utc, actor, action, detail)
SELECT gen_random_uuid(), t.id, t.archived_at_utc, t.archived_by, 'Archived', NULL
FROM email_templates t
WHERE t.archived_at_utc IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM email_template_events e WHERE e.email_template_id = t.id AND e.action = 'Archived');";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "email_template_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    email_template_id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    actor = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    action = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    detail = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_email_template_events", x => x.id);
                    table.ForeignKey(
                        name: "fk_email_template_events_email_templates",
                        column: x => x.email_template_id,
                        principalTable: "email_templates",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_email_template_events_template_time",
                table: "email_template_events",
                columns: new[] { "email_template_id", "occurred_at_utc" });

            // Give every existing template a history to start from: when it was created, and, if
            // it is already archived, when that happened.
            migrationBuilder.Sql(BackfillSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "email_template_events");
        }
    }
}
