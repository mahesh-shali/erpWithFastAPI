using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Erp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCurrenciesAndExportInvoices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "currency_code",
                table: "sales_invoices",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "destination_country",
                table: "sales_invoices",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "exchange_rate",
                table: "sales_invoices",
                type: "numeric(12,4)",
                precision: 12,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "export_tax_mode",
                table: "sales_invoices",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "invoice_type",
                table: "sales_invoices",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "Domestic");

            migrationBuilder.AddColumn<string>(
                name: "port_of_discharge",
                table: "sales_invoices",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "port_of_loading",
                table: "sales_invoices",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "shipping_bill_date",
                table: "sales_invoices",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "shipping_bill_no",
                table: "sales_invoices",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "foreign_rate",
                table: "sales_invoice_lines",
                type: "numeric(14,4)",
                precision: 14,
                scale: 4,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "currencies",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    symbol = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_currencies", x => x.id);
                    table.CheckConstraint("ck_currencies_code", "code ~ '^[A-Z]{3}$' AND code <> 'INR'");
                    table.ForeignKey(
                        name: "fk_currencies_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "currency_rates",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    currency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rate_date = table.Column<DateOnly>(type: "date", nullable: false),
                    rate = table.Column<decimal>(type: "numeric(12,4)", precision: 12, scale: 4, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_currency_rates", x => x.id);
                    table.CheckConstraint("ck_currency_rates_rate", "rate > 0");
                    table.ForeignKey(
                        name: "fk_currency_rates_currencies_currency_id",
                        column: x => x.currency_id,
                        principalTable: "currencies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_currency_rates_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "pages",
                columns: new[] { "id", "group_id", "is_active", "is_implemented", "key", "name", "route", "sort_order" },
                values: new object[] { 62, 107, true, true, "currencies", "Currencies", "/master/currencies", 20 });

            migrationBuilder.InsertData(
                table: "role_page_permissions",
                columns: new[] { "id", "can_delete", "can_read", "can_update", "can_write", "is_restricted", "is_visible", "organization_id", "page_id", "role_id", "updated_at", "updated_by_user_id" },
                values: new object[,]
                {
                    { 162, true, true, true, true, false, true, null, 62, 1, null, null },
                    { 262, false, true, false, false, false, true, null, 62, 2, null, null },
                    { 462, false, true, true, true, false, true, null, 62, 4, null, null }
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_invoices_export",
                table: "sales_invoices",
                sql: "(invoice_type = 'Domestic' AND currency_code IS NULL AND exchange_rate IS NULL AND export_tax_mode IS NULL) OR (invoice_type = 'Export' AND currency_code IS NOT NULL AND exchange_rate > 0 AND export_tax_mode IN ('LUT','IGST'))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_invoices_type",
                table: "sales_invoices",
                sql: "invoice_type IN ('Domestic','Export')");

            migrationBuilder.CreateIndex(
                name: "ux_currencies_org_code",
                table: "currencies",
                columns: new[] { "organization_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_currency_rates_organization_id",
                table: "currency_rates",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ux_currency_rates_currency_date",
                table: "currency_rates",
                columns: new[] { "currency_id", "rate_date" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "currency_rates");

            migrationBuilder.DropTable(
                name: "currencies");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_invoices_export",
                table: "sales_invoices");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_invoices_type",
                table: "sales_invoices");

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 162);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 262);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 462);

            migrationBuilder.DeleteData(
                table: "pages",
                keyColumn: "id",
                keyValue: 62);

            migrationBuilder.DropColumn(
                name: "currency_code",
                table: "sales_invoices");

            migrationBuilder.DropColumn(
                name: "destination_country",
                table: "sales_invoices");

            migrationBuilder.DropColumn(
                name: "exchange_rate",
                table: "sales_invoices");

            migrationBuilder.DropColumn(
                name: "export_tax_mode",
                table: "sales_invoices");

            migrationBuilder.DropColumn(
                name: "invoice_type",
                table: "sales_invoices");

            migrationBuilder.DropColumn(
                name: "port_of_discharge",
                table: "sales_invoices");

            migrationBuilder.DropColumn(
                name: "port_of_loading",
                table: "sales_invoices");

            migrationBuilder.DropColumn(
                name: "shipping_bill_date",
                table: "sales_invoices");

            migrationBuilder.DropColumn(
                name: "shipping_bill_no",
                table: "sales_invoices");

            migrationBuilder.DropColumn(
                name: "foreign_rate",
                table: "sales_invoice_lines");
        }
    }
}
