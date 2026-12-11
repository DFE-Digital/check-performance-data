using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSubscriberTokenExpiry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_subscriber_tokens_expires_at_utc",
                table: "subscriber_tokens",
                column: "expires_at_utc");

            // A link in a sent email now expires twelve months after it was minted. Tokens stored
            // before that have no expiry, so they get one here. A confirm link has its own life and
            // is left alone.
            migrationBuilder.Sql(
                """
                UPDATE subscriber_tokens
                SET expires_at_utc = created_at_utc + INTERVAL '12 months'
                WHERE expires_at_utc IS NULL AND scope <> 'ConfirmAddress';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The expiry dates set above stay: nothing records which rows had none before.
            migrationBuilder.DropIndex(
                name: "ix_subscriber_tokens_expires_at_utc",
                table: "subscriber_tokens");
        }
    }
}
