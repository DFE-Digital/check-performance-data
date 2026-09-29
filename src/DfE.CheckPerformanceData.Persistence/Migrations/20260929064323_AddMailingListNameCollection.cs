using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMailingListNameCollection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "pending_first_name",
                table: "subscriber_tokens",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "pending_last_name",
                table: "subscriber_tokens",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "name_collection",
                table: "mailing_lists",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "None");

            migrationBuilder.AddColumn<string>(
                name: "first_name",
                table: "list_subscriptions",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_name",
                table: "list_subscriptions",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "pending_first_name",
                table: "subscriber_tokens");

            migrationBuilder.DropColumn(
                name: "pending_last_name",
                table: "subscriber_tokens");

            migrationBuilder.DropColumn(
                name: "name_collection",
                table: "mailing_lists");

            migrationBuilder.DropColumn(
                name: "first_name",
                table: "list_subscriptions");

            migrationBuilder.DropColumn(
                name: "last_name",
                table: "list_subscriptions");
        }
    }
}
