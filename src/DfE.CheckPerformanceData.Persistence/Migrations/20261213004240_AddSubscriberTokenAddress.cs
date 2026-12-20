using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSubscriberTokenAddress : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Added as nullable, filled from each token's subscriber, then made required, so no
            // stored token is left with an empty address.
            migrationBuilder.AddColumn<string>(
                name: "email_normalised",
                table: "subscriber_tokens",
                type: "character varying(320)",
                maxLength: 320,
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE subscriber_tokens t
                SET email_normalised = s.email_normalised
                FROM subscribers s
                WHERE s.id = t.subscriber_id;
                """);

            migrationBuilder.AlterColumn<string>(
                name: "email_normalised",
                table: "subscriber_tokens",
                type: "character varying(320)",
                maxLength: 320,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(320)",
                oldMaxLength: 320,
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_subscriber_tokens_email_normalised",
                table: "subscriber_tokens",
                column: "email_normalised");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_subscriber_tokens_email_normalised",
                table: "subscriber_tokens");

            migrationBuilder.DropColumn(
                name: "email_normalised",
                table: "subscriber_tokens");
        }
    }
}
