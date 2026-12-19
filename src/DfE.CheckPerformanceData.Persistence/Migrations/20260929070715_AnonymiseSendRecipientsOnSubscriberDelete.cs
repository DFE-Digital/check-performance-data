using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AnonymiseSendRecipientsOnSubscriberDelete : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_notification_send_recipients_subscribers",
                table: "notification_send_recipients");

            migrationBuilder.AlterColumn<Guid>(
                name: "subscriber_id",
                table: "notification_send_recipients",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddForeignKey(
                name: "fk_notification_send_recipients_subscribers",
                table: "notification_send_recipients",
                column: "subscriber_id",
                principalTable: "subscribers",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Rolling back this migration loses any recipient rows an erasure (or a future
            // retention job) has already anonymised: the old schema has no way to hold a row with
            // no subscriber, so keeping them would mean giving each one a fake, made-up subscriber
            // id rather than a real one. Deleting them here is the honest option.
            migrationBuilder.Sql(
                "DELETE FROM notification_send_recipients WHERE subscriber_id IS NULL");

            migrationBuilder.DropForeignKey(
                name: "fk_notification_send_recipients_subscribers",
                table: "notification_send_recipients");

            migrationBuilder.AlterColumn<Guid>(
                name: "subscriber_id",
                table: "notification_send_recipients",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AddForeignKey(
                name: "fk_notification_send_recipients_subscribers",
                table: "notification_send_recipients",
                column: "subscriber_id",
                principalTable: "subscribers",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
