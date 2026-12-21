using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Erp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddFinancialStatements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "menu_groups",
                columns: new[] { "id", "key", "module_id", "name", "sort_order" },
                values: new object[] { 606, "accounts-statements", 6, "Financial Statements", 50 });

            migrationBuilder.InsertData(
                table: "pages",
                columns: new[] { "id", "group_id", "is_active", "is_implemented", "key", "name", "route", "sort_order" },
                values: new object[,]
                {
                    { 77, 606, true, true, "profit-and-loss", "Profit & Loss", "/accounts/profit-and-loss", 10 },
                    { 78, 606, true, true, "balance-sheet", "Balance Sheet", "/accounts/balance-sheet", 20 }
                });

            migrationBuilder.InsertData(
                table: "role_page_permissions",
                columns: new[] { "id", "can_delete", "can_read", "can_update", "can_write", "is_restricted", "is_visible", "organization_id", "page_id", "role_id", "updated_at", "updated_by_user_id" },
                values: new object[,]
                {
                    { 177, false, true, false, false, false, true, null, 77, 1, null, null },
                    { 178, false, true, false, false, false, true, null, 78, 1, null, null },
                    { 277, false, false, false, false, false, false, null, 77, 2, null, null },
                    { 278, false, false, false, false, false, false, null, 78, 2, null, null },
                    { 477, false, true, false, false, false, true, null, 77, 4, null, null },
                    { 478, false, true, false, false, false, true, null, 78, 4, null, null }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 177);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 178);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 277);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 278);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 477);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 478);

            migrationBuilder.DeleteData(
                table: "pages",
                keyColumn: "id",
                keyValue: 77);

            migrationBuilder.DeleteData(
                table: "pages",
                keyColumn: "id",
                keyValue: 78);

            migrationBuilder.DeleteData(
                table: "menu_groups",
                keyColumn: "id",
                keyValue: 606);
        }
    }
}
