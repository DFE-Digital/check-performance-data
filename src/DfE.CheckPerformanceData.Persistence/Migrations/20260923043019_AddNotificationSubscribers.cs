using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNotificationSubscribers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "mailing_lists",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_mailing_lists", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "subscribers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_sub = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    email_normalised = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    display_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    origin = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    confirmed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    digest_cadence = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "Immediate"),
                    suppressed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    suppression_reason = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    organisation_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ukprn = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    last_seen_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_subscribers", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "list_subscriptions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    subscriber_id = table.Column<Guid>(type: "uuid", nullable: false),
                    mailing_list_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_list_subscriptions", x => x.id);
                    table.ForeignKey(
                        name: "fk_list_subscriptions_mailing_lists",
                        column: x => x.mailing_list_id,
                        principalTable: "mailing_lists",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_list_subscriptions_subscribers",
                        column: x => x.subscriber_id,
                        principalTable: "subscribers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "page_subscriptions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    subscriber_id = table.Column<Guid>(type: "uuid", nullable: false),
                    page_node_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_page_subscriptions", x => x.id);
                    table.ForeignKey(
                        name: "fk_page_subscriptions_page_nodes",
                        column: x => x.page_node_id,
                        principalTable: "PageNodes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_page_subscriptions_subscribers",
                        column: x => x.subscriber_id,
                        principalTable: "subscribers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "subscriber_tokens",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    subscriber_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    scope = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    page_node_id = table.Column<Guid>(type: "uuid", nullable: true),
                    mailing_list_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    used_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    revoked_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_subscriber_tokens", x => x.id);
                    table.ForeignKey(
                        name: "fk_subscriber_tokens_subscribers",
                        column: x => x.subscriber_id,
                        principalTable: "subscribers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_list_subscriptions_mailing_list_id",
                table: "list_subscriptions",
                column: "mailing_list_id");

            migrationBuilder.CreateIndex(
                name: "ux_list_subscriptions_subscriber_list",
                table: "list_subscriptions",
                columns: new[] { "subscriber_id", "mailing_list_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_mailing_lists_key",
                table: "mailing_lists",
                column: "key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_page_subscriptions_page_node_id",
                table: "page_subscriptions",
                column: "page_node_id");

            migrationBuilder.CreateIndex(
                name: "ux_page_subscriptions_subscriber_page",
                table: "page_subscriptions",
                columns: new[] { "subscriber_id", "page_node_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_subscriber_tokens_subscriber_id",
                table: "subscriber_tokens",
                column: "subscriber_id");

            migrationBuilder.CreateIndex(
                name: "ux_subscriber_tokens_token_hash",
                table: "subscriber_tokens",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_subscribers_email_normalised",
                table: "subscribers",
                column: "email_normalised",
                unique: true,
                filter: "user_sub IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_subscribers_suppressed_at_utc",
                table: "subscribers",
                column: "suppressed_at_utc");

            migrationBuilder.CreateIndex(
                name: "ux_subscribers_user_sub",
                table: "subscribers",
                column: "user_sub",
                unique: true,
                filter: "user_sub IS NOT NULL");
            // Page watching is for signed-in people only: an endpoint that emails an unverified
            // stranger every time a page changes is an abuse primitive, and page paths are
            // enumerable from the sitemap. Mailing lists are deliberately open to both.
            //
            // A CHECK constraint cannot see another table and a foreign key cannot target a partial
            // unique index, so the asymmetry is enforced by a trigger — the same mechanism the audit
            // immutability rule already uses. It lives at the database rather than in a service so
            // that a future importer, backfill or admin screen cannot route around it.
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

            migrationBuilder.Sql(@"
CREATE TRIGGER trg_page_subscriptions_require_signed_in
BEFORE INSERT OR UPDATE ON page_subscriptions
FOR EACH ROW EXECUTE FUNCTION require_signed_in_subscriber_for_page_watch();");
        }


        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                @"DROP TRIGGER IF EXISTS trg_page_subscriptions_require_signed_in ON page_subscriptions;");
            migrationBuilder.Sql(
                @"DROP FUNCTION IF EXISTS require_signed_in_subscriber_for_page_watch();");
            migrationBuilder.DropTable(
                name: "list_subscriptions");

            migrationBuilder.DropTable(
                name: "page_subscriptions");

            migrationBuilder.DropTable(
                name: "subscriber_tokens");

            migrationBuilder.DropTable(
                name: "mailing_lists");

            migrationBuilder.DropTable(
                name: "subscribers");
        }
    }
}
