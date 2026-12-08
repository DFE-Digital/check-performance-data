using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ClearPlainHashRateLimitKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Rate-limit keys are now an HMAC of the key, not a plain SHA-256. A plain hash of an
            // address or a client IP is reversed by guessing, so the old rows go. The counters
            // last a day at most, so emptying the table only restarts the current windows.
            migrationBuilder.Sql("DELETE FROM notification_rate_limits;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to restore: the deleted rows were short-lived counters.
        }
    }
}
