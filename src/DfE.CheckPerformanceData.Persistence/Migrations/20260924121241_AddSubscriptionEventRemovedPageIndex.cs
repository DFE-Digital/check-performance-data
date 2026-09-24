using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSubscriptionEventRemovedPageIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_subscription_events_removed_page_lookup",
                table: "subscription_events",
                columns: new[] { "subscriber_id", "page_node_id", "occurred_at_utc" },
                filter: "kind = 'Removed' AND target = 'Page'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_subscription_events_removed_page_lookup",
                table: "subscription_events");
        }
    }
}
