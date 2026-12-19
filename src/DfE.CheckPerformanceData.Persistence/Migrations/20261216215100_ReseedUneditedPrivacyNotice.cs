using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <summary>
    /// The privacy notice is a content block, seeded from the view's default text the first time the
    /// page renders. A changed default reaches only a database with no block. This deletes the
    /// "privacy" block (and the short-lived "privacy-v2" block) where no admin has edited it: the
    /// block has only its seeded version. The next render seeds the current text.
    ///
    /// An admin's edited block is kept, because its wording is theirs. Only the internal review notes
    /// that the old default text carried (a Razor comment inside the seeded string, shown as text on
    /// the page) are removed from it. A note runs from "@* REVIEW BEFORE GO-LIVE" to the next "*@" and
    /// holds no "*", so the pattern cannot reach past one note.
    ///
    /// Down does nothing: the deleted blocks were copies of the view's default text, and the view
    /// seeds them again.
    /// </summary>
    public partial class ReseedUneditedPrivacyNotice : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "ContentBlocks" b
                WHERE b."Key" IN ('privacy', 'privacy-v2')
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
