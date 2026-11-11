using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEmailLogResendOf : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "resend_of_id",
                table: "email_log_entries",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_email_log_entries_resend_of_id",
                table: "email_log_entries",
                column: "resend_of_id");

            migrationBuilder.AddForeignKey(
                name: "FK_email_log_entries_email_log_entries_resend_of_id",
                table: "email_log_entries",
                column: "resend_of_id",
                principalTable: "email_log_entries",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_email_log_entries_email_log_entries_resend_of_id",
                table: "email_log_entries");

            migrationBuilder.DropIndex(
                name: "ix_email_log_entries_resend_of_id",
                table: "email_log_entries");

            migrationBuilder.DropColumn(
                name: "resend_of_id",
                table: "email_log_entries");
        }
    }
}
