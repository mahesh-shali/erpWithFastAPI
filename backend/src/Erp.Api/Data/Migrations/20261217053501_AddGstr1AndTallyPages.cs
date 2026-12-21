using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Erp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddGstr1AndTallyPages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "menu_groups",
                columns: new[] { "id", "key", "module_id", "name", "sort_order" },
                values: new object[] { 906, "reports-gst", 9, "GST & Tally", 50 });

            migrationBuilder.InsertData(
                table: "pages",
                columns: new[] { "id", "group_id", "is_active", "is_implemented", "key", "name", "route", "sort_order" },
                values: new object[,]
                {
                    { 72, 906, true, true, "gstr1", "GSTR-1", "/reports/gstr1", 10 },
                    { 73, 906, true, true, "tally-upload", "Tally Upload", "/reports/tally", 20 }
                });

            migrationBuilder.InsertData(
                table: "role_page_permissions",
                columns: new[] { "id", "can_delete", "can_read", "can_update", "can_write", "is_restricted", "is_visible", "organization_id", "page_id", "role_id", "updated_at", "updated_by_user_id" },
                values: new object[,]
                {
                    { 172, false, true, false, false, false, true, null, 72, 1, null, null },
                    { 173, false, true, false, false, false, true, null, 73, 1, null, null },
                    { 272, false, false, false, false, false, false, null, 72, 2, null, null },
                    { 273, false, false, false, false, false, false, null, 73, 2, null, null },
                    { 472, false, true, false, false, false, true, null, 72, 4, null, null },
                    { 473, false, true, false, false, false, true, null, 73, 4, null, null }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 172);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 173);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 272);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 273);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 472);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 473);

            migrationBuilder.DeleteData(
                table: "pages",
                keyColumn: "id",
                keyValue: 72);

            migrationBuilder.DeleteData(
                table: "pages",
                keyColumn: "id",
                keyValue: 73);

            migrationBuilder.DeleteData(
                table: "menu_groups",
                keyColumn: "id",
                keyValue: 906);
        }
    }
}
