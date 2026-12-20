using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNotificationWorkQueueIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Plain CREATE INDEX, not CONCURRENTLY. These tables hold only a few rows in every
            // environment, so the build lock is short, and the migration stays in one transaction.
            migrationBuilder.RenameIndex(
                name: "ix_subscribers_email_normalised",
                table: "subscribers",
                newName: "ux_subscribers_email_anonymous");

            migrationBuilder.CreateIndex(
                name: "ix_subscribers_email_normalised",
                table: "subscribers",
                column: "email_normalised");

            migrationBuilder.CreateIndex(
                name: "ix_notification_send_recipients_sending",
                table: "notification_send_recipients",
                column: "claimed_at_utc",
                filter: "status = 'Sending'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_subscribers_email_normalised",
                table: "subscribers");

            migrationBuilder.DropIndex(
                name: "ix_notification_send_recipients_sending",
                table: "notification_send_recipients");

            migrationBuilder.RenameIndex(
                name: "ux_subscribers_email_anonymous",
                table: "subscribers",
                newName: "ix_subscribers_email_normalised");
        }
    }
}
