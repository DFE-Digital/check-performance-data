using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AllowConfirmedAnonymousPageFollows : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "first_name",
                table: "page_subscriptions",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_name",
                table: "page_subscriptions",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            // A page follow needs a subscriber who is signed in, or who has clicked the link in a
            // confirmation email. An address that somebody only typed into a form gets no page
            // mail. The rule stays in the database, so an importer or an admin screen cannot skip
            // it. The trigger keeps its name and calls this function.
            migrationBuilder.Sql(@"
CREATE OR REPLACE FUNCTION require_signed_in_subscriber_for_page_watch()
RETURNS trigger AS $$
DECLARE
    sub text;
    confirmed timestamp with time zone;
BEGIN
    SELECT user_sub, confirmed_at_utc INTO sub, confirmed FROM subscribers WHERE id = NEW.subscriber_id;
    IF sub IS NULL AND confirmed IS NULL THEN
        RAISE EXCEPTION
            'page_subscriptions requires a signed-in or confirmed subscriber: subscriber % has no user_sub and is not confirmed',
            NEW.subscriber_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Puts back the signed-in-only rule for new rows. Rows that already exist stay.
            migrationBuilder.Sql(@"
CREATE OR REPLACE FUNCTION require_signed_in_subscriber_for_page_watch()
RETURNS trigger AS $$
DECLARE
    sub text;
BEGIN
    SELECT user_sub INTO sub FROM subscribers WHERE id = NEW.subscriber_id;
    IF sub IS NULL THEN
        RAISE EXCEPTION
            'page_subscriptions requires a signed-in subscriber: subscriber % has no user_sub',
            NEW.subscriber_id;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;");

            migrationBuilder.DropColumn(
                name: "first_name",
                table: "page_subscriptions");

            migrationBuilder.DropColumn(
                name: "last_name",
                table: "page_subscriptions");
        }
    }
}
