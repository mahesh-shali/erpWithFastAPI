using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Erp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCategoriesAndHsnCodes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "hsn_codes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    kind = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    tax_rate = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_hsn_codes", x => x.id);
                    table.CheckConstraint("ck_hsn_codes_code", "code ~ '^[0-9]{4,8}$'");
                    table.CheckConstraint("ck_hsn_codes_kind", "kind IN ('HSN', 'SAC')");
                    table.CheckConstraint("ck_hsn_codes_tax_rate", "tax_rate >= 0 AND tax_rate <= 100");
                    table.ForeignKey(
                        name: "fk_hsn_codes_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "item_categories",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_item_categories", x => x.id);
                    table.ForeignKey(
                        name: "fk_item_categories_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "pages",
                columns: new[] { "id", "group_id", "is_active", "is_implemented", "key", "name", "route", "sort_order" },
                values: new object[,]
                {
                    { 65, 106, true, true, "categories", "Categories", "/master/categories", 30 },
                    { 66, 106, true, true, "hsn-codes", "HSN / SAC Codes", "/master/hsn-codes", 40 }
                });

            migrationBuilder.InsertData(
                table: "role_page_permissions",
                columns: new[] { "id", "can_delete", "can_read", "can_update", "can_write", "is_restricted", "is_visible", "organization_id", "page_id", "role_id", "updated_at", "updated_by_user_id" },
                values: new object[,]
                {
                    { 165, true, true, true, true, false, true, null, 65, 1, null, null },
                    { 166, true, true, true, true, false, true, null, 66, 1, null, null },
                    { 265, false, true, false, false, false, true, null, 65, 2, null, null },
                    { 266, false, true, false, false, false, true, null, 66, 2, null, null },
                    { 465, false, true, true, true, false, true, null, 65, 4, null, null },
                    { 466, false, true, true, true, false, true, null, 66, 4, null, null }
                });

            migrationBuilder.CreateIndex(
                name: "ux_hsn_codes_org_code",
                table: "hsn_codes",
                columns: new[] { "organization_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_item_categories_org_name",
                table: "item_categories",
                columns: new[] { "organization_id", "name" },
                unique: true);

            // Fill the masters from what items already carry: each category name once (ignoring case; the first spelling
            // wins, and items are set to that spelling), and each well-formed HSN / SAC code at the GST rate most of its
            // items use. Free-text codes that aren't 4 to 8 digits stay on their items and out of the master.
            migrationBuilder.Sql("""
                INSERT INTO item_categories (organization_id, name, is_active)
                SELECT DISTINCT ON (organization_id, lower(category)) organization_id, category, true
                FROM products
                WHERE category IS NOT NULL AND btrim(category) <> ''
                ORDER BY organization_id, lower(category), category
                ON CONFLICT (organization_id, name) DO NOTHING;

                UPDATE products p SET category = c.name
                FROM item_categories c
                WHERE c.organization_id = p.organization_id AND lower(c.name) = lower(p.category) AND p.category <> c.name;

                INSERT INTO hsn_codes (organization_id, code, kind, tax_rate, is_active)
                SELECT organization_id, hsn_code, CASE WHEN hsn_code LIKE '99%' THEN 'SAC' ELSE 'HSN' END,
                       mode() WITHIN GROUP (ORDER BY tax_rate), true
                FROM products
                WHERE hsn_code ~ '^[0-9]{4,8}$'
                GROUP BY organization_id, hsn_code
                ON CONFLICT (organization_id, code) DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "hsn_codes");

            migrationBuilder.DropTable(
                name: "item_categories");

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 165);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 166);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 265);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 266);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 465);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 466);

            migrationBuilder.DeleteData(
                table: "pages",
                keyColumn: "id",
                keyValue: 65);

            migrationBuilder.DeleteData(
                table: "pages",
                keyColumn: "id",
                keyValue: 66);
        }
    }
}
