using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEmailTemplatePublishWindows : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "deleted_at_utc",
                table: "email_template_versions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "deleted_by",
                table: "email_template_versions",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "publish_from_utc",
                table: "email_template_versions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "publish_to_utc",
                table: "email_template_versions",
                type: "timestamp with time zone",
                nullable: true);

            // Give every version a window derived from its publish history, so the resolver picks
            // exactly the same version the old flag did. The version that still carries the flag gets
            // an open window from when it was published (or created, if that timestamp is missing);
            // every earlier, superseded version gets an end at the moment the next one after it was
            // published, so the history reads the same as it always did.
            migrationBuilder.Sql("""
                WITH published AS (
                    SELECT id, email_template_id, is_published, created_at_utc, published_at_utc,
                           LEAD(published_at_utc) OVER (
                               PARTITION BY email_template_id ORDER BY published_at_utc, version_id) AS next_published_at
                    FROM email_template_versions
                    WHERE is_published OR published_at_utc IS NOT NULL
                )
                UPDATE email_template_versions v
                SET publish_from_utc = COALESCE(p.published_at_utc, v.created_at_utc),
                    publish_to_utc   = CASE WHEN p.is_published THEN NULL ELSE p.next_published_at END
                FROM published p
                WHERE v.id = p.id;
                """);

            // A system template's version 1 that nobody has ever touched — never saved, never
            // renamed, the template itself never re-described — is published here so a database that
            // seeded it before this migration ran ends up exactly where a fresh environment's own
            // seeder now leaves it: usable out of the box. The key literals are written out rather
            // than referenced from the catalogue, because a migration is a frozen snapshot and must
            // keep the same meaning even if the catalogue's constants are ever renamed.
            migrationBuilder.Sql("""
                UPDATE email_template_versions v
                SET publish_from_utc = now(), published_at_utc = now(), published_by = 'system'
                FROM email_templates t
                WHERE v.email_template_id = t.id
                  AND t.key IN ('page-changed', 'list-signup-confirmation')
                  AND t.created_by = 'system' AND t.updated_by = 'system'
                  AND v.version_id = 1 AND v.created_by = 'system'
                  AND v.updated_at_utc IS NULL AND v.minor_version = 0
                  AND NOT v.is_published AND v.published_at_utc IS NULL
                  AND (SELECT count(*) FROM email_template_versions o WHERE o.email_template_id = t.id) = 1;
                """);

            // Fail closed: if the windows just written would make any template resolve to a
            // different version than its old published flag pointed at, abort rather than silently
            // start sending different words than were being sent a moment before this migration ran.
            // The reverse direction matters too: a template with no flagged row had nothing live
            // under the old model, so the new windows must not resolve one live for it either,
            // except the two untouched system seeds the block above published as part of moving
            // seeding onto this same window model.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                  IF EXISTS (
                    SELECT 1 FROM email_template_versions f
                    WHERE f.is_published
                      AND f.id IS DISTINCT FROM (
                        SELECT w.id FROM email_template_versions w
                        WHERE w.email_template_id = f.email_template_id
                          AND w.publish_from_utc <= now()
                          AND (w.publish_to_utc IS NULL OR w.publish_to_utc > now())
                        ORDER BY w.publish_from_utc DESC, w.version_id DESC
                        LIMIT 1)
                  ) THEN
                    RAISE EXCEPTION 'Email template publish windows do not reproduce the published versions';
                  END IF;

                  IF EXISTS (
                    SELECT 1 FROM email_templates t
                    WHERE NOT EXISTS (
                        SELECT 1 FROM email_template_versions p
                        WHERE p.email_template_id = t.id AND p.is_published)
                      AND EXISTS (
                        SELECT 1 FROM email_template_versions w
                        WHERE w.email_template_id = t.id
                          AND w.publish_from_utc <= now()
                          AND (w.publish_to_utc IS NULL OR w.publish_to_utc > now()))
                      AND NOT (
                        t.key IN ('page-changed', 'list-signup-confirmation')
                        AND EXISTS (
                          SELECT 1 FROM email_template_versions s
                          WHERE s.email_template_id = t.id AND s.version_id = 1 AND s.published_by = 'system'))
                  ) THEN
                    RAISE EXCEPTION 'Email template publish windows resolve a template live that had nothing published before this migration';
                  END IF;
                END $$;
                """);

            migrationBuilder.DropIndex(
                name: "ux_email_template_versions_one_published",
                table: "email_template_versions");

            migrationBuilder.DropColumn(
                name: "is_published",
                table: "email_template_versions");

            migrationBuilder.CreateIndex(
                name: "ix_notification_sends_email_template_version_id",
                table: "notification_sends",
                column: "email_template_version_id");

            migrationBuilder.CreateIndex(
                name: "ix_email_template_versions_template_window",
                table: "email_template_versions",
                columns: new[] { "email_template_id", "publish_from_utc" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_email_template_versions_window",
                table: "email_template_versions",
                sql: "publish_to_utc IS NULL OR (publish_from_utc IS NOT NULL AND publish_to_utc >= publish_from_utc)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_notification_sends_email_template_version_id",
                table: "notification_sends");

            migrationBuilder.DropIndex(
                name: "ix_email_template_versions_template_window",
                table: "email_template_versions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_email_template_versions_window",
                table: "email_template_versions");

            migrationBuilder.AddColumn<bool>(
                name: "is_published",
                table: "email_template_versions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Reconstruct the flag from whatever windows currently resolve as live, excluding a
            // version someone deleted after this migration first ran — the flag has no way to
            // represent a deleted row, so the safest reading is "nothing published" for that template.
            migrationBuilder.Sql("""
                UPDATE email_template_versions v
                SET is_published = true
                WHERE v.id IN (
                    SELECT DISTINCT ON (w.email_template_id) w.id
                    FROM email_template_versions w
                    WHERE w.deleted_at_utc IS NULL
                      AND w.publish_from_utc <= now()
                      AND (w.publish_to_utc IS NULL OR w.publish_to_utc > now())
                    ORDER BY w.email_template_id, w.publish_from_utc DESC, w.version_id DESC
                );
                """);

            migrationBuilder.CreateIndex(
                name: "ux_email_template_versions_one_published",
                table: "email_template_versions",
                column: "email_template_id",
                unique: true,
                filter: "is_published");

            migrationBuilder.DropColumn(
                name: "deleted_at_utc",
                table: "email_template_versions");

            migrationBuilder.DropColumn(
                name: "deleted_by",
                table: "email_template_versions");

            migrationBuilder.DropColumn(
                name: "publish_from_utc",
                table: "email_template_versions");

            migrationBuilder.DropColumn(
                name: "publish_to_utc",
                table: "email_template_versions");
        }
    }
}
