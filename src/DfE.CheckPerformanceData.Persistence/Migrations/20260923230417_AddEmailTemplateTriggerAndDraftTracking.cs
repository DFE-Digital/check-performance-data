using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEmailTemplateTriggerAndDraftTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "trigger",
                table: "email_templates",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "PagePublished");

            migrationBuilder.AddColumn<int>(
                name: "minor_version",
                table: "email_template_versions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "updated_at_utc",
                table: "email_template_versions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "updated_by",
                table: "email_template_versions",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "trigger",
                table: "email_templates");

            migrationBuilder.DropColumn(
                name: "minor_version",
                table: "email_template_versions");

            migrationBuilder.DropColumn(
                name: "updated_at_utc",
                table: "email_template_versions");

            migrationBuilder.DropColumn(
                name: "updated_by",
                table: "email_template_versions");
        }
    }
}
