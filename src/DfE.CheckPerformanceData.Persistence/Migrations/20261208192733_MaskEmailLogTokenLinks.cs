using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MaskEmailLogTokenLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The email log keeps no live link: the token in a confirm, preferences or unsubscribe
            // link is replaced by [redacted], as EmailLinkRedaction does for a new row. A token is
            // base64url text of 43 characters, so the match stops at any other character. A shorter
            // segment, such as "sample" in a test email, is not a token. The personalisation is
            // jsonb, and a token holds no character that JSON escapes, so its text form is safe.
            const string pattern = "(/notifications/(confirm|preferences|unsubscribe)/)[A-Za-z0-9_-]{32,}";
            const string has = "~* '/notifications/(confirm|preferences|unsubscribe)/[A-Za-z0-9_-]{32}'";
            migrationBuilder.Sql($"""
                UPDATE email_log_entries SET
                    personalisation = regexp_replace(personalisation::text, '{pattern}', '\1[redacted]', 'gi')::jsonb,
                    subject = regexp_replace(subject, '{pattern}', '\1[redacted]', 'gi'),
                    unsubscribe_url = regexp_replace(unsubscribe_url, '{pattern}', '\1[redacted]', 'gi'),
                    outcome_detail = regexp_replace(outcome_detail, '{pattern}', '\1[redacted]', 'gi')
                WHERE personalisation::text {has}
                   OR subject {has}
                   OR unsubscribe_url {has}
                   OR outcome_detail {has};
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to restore: the tokens were never kept anywhere else.
        }
    }
}
