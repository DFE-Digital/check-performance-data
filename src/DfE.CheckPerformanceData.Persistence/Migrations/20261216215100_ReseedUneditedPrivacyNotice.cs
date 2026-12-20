using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <summary>
    /// The privacy notice is a content block, seeded from the view's default text the first time the
    /// page renders. A changed default reaches only a database with no block. This deletes the
    /// "privacy" block (and the short-lived "privacy-v2" block) where it is still the old seed: it has
    /// no version above 1, and it still carries the "REVIEW BEFORE GO-LIVE" notes that every old
    /// default text held. The next render seeds the current text.
    ///
    /// The notes are what mark a seed. Content staging and an admin's create also make a block with
    /// one version, but that block holds an approved notice with no internal notes, so it is kept.
    ///
    /// An admin's edited block is kept, because its wording is theirs. Only the internal review notes
    /// that the old default text carried (a Razor comment inside the seeded string, shown as text on
    /// the page) are removed from it. A note runs from "@* REVIEW BEFORE GO-LIVE" to the next "*@" and
    /// holds no "*", so the pattern cannot reach past one note.
    ///
    /// Down does nothing: the blocks it took away were copies of an old default text, and the view
    /// seeds the current one.
    /// </summary>
    public partial class ReseedUneditedPrivacyNotice : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "ContentBlocks" b
                WHERE b."Key" IN ('privacy', 'privacy-v2')
                  AND b."Value" LIKE '%REVIEW BEFORE GO-LIVE%'
                  AND NOT EXISTS (
                      SELECT 1 FROM "ContentBlockVersions" v
                      WHERE v."ContentBlockId" = b."Id" AND v."VersionNumber" > 1);

                UPDATE "ContentBlocks"
                SET "Value" = regexp_replace("Value", '@\* REVIEW BEFORE GO-LIVE[^*]*\*@', '', 'g'),
                    "ValuePlainText" = regexp_replace("ValuePlainText", '@\* REVIEW BEFORE GO-LIVE[^*]*\*@', '', 'g')
                WHERE "Key" IN ('privacy', 'privacy-v2')
                  AND ("Value" LIKE '%REVIEW BEFORE GO-LIVE%' OR "ValuePlainText" LIKE '%REVIEW BEFORE GO-LIVE%');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
