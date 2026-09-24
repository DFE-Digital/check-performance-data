using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSubscriptionEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "subscription_events",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    target = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    subscriber_id = table.Column<Guid>(type: "uuid", nullable: true),
                    page_node_id = table.Column<Guid>(type: "uuid", nullable: true),
                    mailing_list_id = table.Column<Guid>(type: "uuid", nullable: true),
                    source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "user"),
                    occurred_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_subscription_events", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_subscription_events_occurred_at_utc",
                table: "subscription_events",
                column: "occurred_at_utc");

            migrationBuilder.CreateIndex(
                name: "ix_subscription_events_subscriber_occurred",
                table: "subscription_events",
                columns: new[] { "subscriber_id", "occurred_at_utc" });

            // Every unsubscribe path hard-deletes the page_subscriptions / list_subscriptions row,
            // so nothing else records that anyone ever left. A trigger is used rather than a
            // service-level writer because there are several code paths that add or remove a
            // subscription, several of them via ExecuteDeleteAsync — a service-level writer would
            // be one forgotten call away from silently wrong statistics. A row-level trigger fires
            // for every path, including bulk deletes and anything written later, the same reasoning
            // already used for the page-watch sign-in trigger and the audit-immutability trigger.
            //
            // Two trigger functions, one per table, because a PL/pgSQL expression referencing
            // NEW.page_node_id fails on list_subscriptions, which has no such column.
            //
            // AFTER, not BEFORE: a rejected insert (the sign-in trigger raises) must not log a join.
            migrationBuilder.Sql(@"
CREATE OR REPLACE FUNCTION record_page_subscription_event() RETURNS trigger AS $$
DECLARE
    src text := COALESCE(NULLIF(current_setting('cpd.subscription_change_source', true), ''), 'user');
BEGIN
    IF TG_OP = 'INSERT' THEN
        INSERT INTO subscription_events (kind, target, subscriber_id, page_node_id, source, occurred_at_utc)
        VALUES ('Added', 'Page', NEW.subscriber_id, NEW.page_node_id, src, NEW.created_at_utc);
        RETURN NEW;
    END IF;
    INSERT INTO subscription_events (kind, target, subscriber_id, page_node_id, source, occurred_at_utc)
    VALUES ('Removed', 'Page', OLD.subscriber_id, OLD.page_node_id, src, now());
    RETURN OLD;
END;
$$ LANGUAGE plpgsql;");

            migrationBuilder.Sql(@"
CREATE TRIGGER trg_page_subscriptions_record_event
AFTER INSERT OR DELETE ON page_subscriptions
FOR EACH ROW EXECUTE FUNCTION record_page_subscription_event();");

            migrationBuilder.Sql(@"
CREATE OR REPLACE FUNCTION record_list_subscription_event() RETURNS trigger AS $$
DECLARE
    src text := COALESCE(NULLIF(current_setting('cpd.subscription_change_source', true), ''), 'user');
BEGIN
    IF TG_OP = 'INSERT' THEN
        INSERT INTO subscription_events (kind, target, subscriber_id, mailing_list_id, source, occurred_at_utc)
        VALUES ('Added', 'List', NEW.subscriber_id, NEW.mailing_list_id, src, NEW.created_at_utc);
        RETURN NEW;
    END IF;
    INSERT INTO subscription_events (kind, target, subscriber_id, mailing_list_id, source, occurred_at_utc)
    VALUES ('Removed', 'List', OLD.subscriber_id, OLD.mailing_list_id, src, now());
    RETURN OLD;
END;
$$ LANGUAGE plpgsql;");

            migrationBuilder.Sql(@"
CREATE TRIGGER trg_list_subscriptions_record_event
AFTER INSERT OR DELETE ON list_subscriptions
FOR EACH ROW EXECUTE FUNCTION record_list_subscription_event();");

            // Backfill: every surviving row's own join becomes visible on the growth chart. A
            // deletion that happened before this migration ran leaves no trace — the chart is exact
            // at "now" and can only understate earlier levels for pre-ledger removals.
            migrationBuilder.Sql(@"
INSERT INTO subscription_events (kind, target, subscriber_id, page_node_id, source, occurred_at_utc)
SELECT 'Added', 'Page', subscriber_id, page_node_id, 'backfill', created_at_utc FROM page_subscriptions;");

            migrationBuilder.Sql(@"
INSERT INTO subscription_events (kind, target, subscriber_id, mailing_list_id, source, occurred_at_utc)
SELECT 'Added', 'List', subscriber_id, mailing_list_id, 'backfill', created_at_utc FROM list_subscriptions;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS trg_page_subscriptions_record_event ON page_subscriptions;");
            migrationBuilder.Sql(@"DROP FUNCTION IF EXISTS record_page_subscription_event();");
            migrationBuilder.Sql(@"DROP TRIGGER IF EXISTS trg_list_subscriptions_record_event ON list_subscriptions;");
            migrationBuilder.Sql(@"DROP FUNCTION IF EXISTS record_list_subscription_event();");

            migrationBuilder.DropTable(
                name: "subscription_events");
        }
    }
}
