using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OrderReconcileDueIndexLikeTheClaim : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_notification_sends_delivery_due",
                table: "notification_sends");

            migrationBuilder.CreateIndex(
                name: "ix_notification_sends_delivery_due",
                table: "notification_sends",
                columns: new[] { "delivery_next_check_at_utc", "created_at_utc" },
                filter: "delivery_reconciled_at_utc IS NULL")
                .Annotation("Npgsql:IndexNullSortOrder", new[] { NullSortOrder.NullsFirst, NullSortOrder.NullsLast });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_notification_sends_delivery_due",
                table: "notification_sends");

            migrationBuilder.CreateIndex(
                name: "ix_notification_sends_delivery_due",
                table: "notification_sends",
                column: "delivery_next_check_at_utc",
                filter: "delivery_reconciled_at_utc IS NULL");
        }
    }
}
