using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DfE.CheckPerformanceData.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddNotifyServiceSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "notify_service_settings",
                columns: table => new
                {
                    id = table.Column<short>(type: "smallint", nullable: false),
                    api_key_protected = table.Column<string>(type: "text", nullable: true),
                    api_key_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    api_key_last4 = table.Column<string>(type: "character(4)", fixedLength: true, maxLength: 4, nullable: true),
                    api_key_set_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    api_key_set_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    generic_email_template_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reply_to_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sending_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false, defaultValue: 0)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_notify_service_settings", x => x.id);
                    table.CheckConstraint("ck_notify_service_settings_single_row", "id = 1");
                });

            migrationBuilder.InsertData(
                table: "notify_service_settings",
                columns: new[] { "id", "api_key_last4", "api_key_name", "api_key_protected", "api_key_set_at_utc", "api_key_set_by", "generic_email_template_id", "reply_to_id", "updated_at_utc", "updated_by" },
                values: new object[] { (short)1, null, null, null, null, null, null, null, null, null });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "notify_service_settings");
        }
    }
}
