using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Erp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddProformaInvoices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "proforma_invoices",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    customer_po_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    proforma_date = table.Column<DateOnly>(type: "date", nullable: false),
                    valid_until = table.Column<DateOnly>(type: "date", nullable: true),
                    payment_terms = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    remarks = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    billing_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    billing_address = table.Column<string>(type: "character varying(800)", maxLength: 800, nullable: true),
                    billing_tax_id = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    billing_state = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    sub_total = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    tax_total = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    round_off = table.Column<decimal>(type: "numeric(8,2)", precision: 8, scale: 2, nullable: false),
                    grand_total = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    advance_percent = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    advance_amount = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    submitted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    cancelled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_proforma_invoices", x => x.id);
                    table.CheckConstraint("ck_proforma_invoices_advance", "advance_percent >= 0 AND advance_percent <= 100");
                    table.CheckConstraint("ck_proforma_invoices_status", "status IN ('Draft','Submitted','Cancelled')");
                    table.ForeignKey(
                        name: "fk_proforma_invoices_customer_pos_customer_po_id",
                        column: x => x.customer_po_id,
                        principalTable: "customer_pos",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_proforma_invoices_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_proforma_invoices_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "proforma_invoice_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    proforma_invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    customer_po_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    hsn_code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    rate = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    tax_rate = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    tax_amount = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_proforma_invoice_lines", x => x.id);
                    table.CheckConstraint("ck_proforma_invoice_lines_quantity", "quantity > 0");
                    table.ForeignKey(
                        name: "fk_proforma_invoice_lines_customer_po_lines_customer_po_line_id",
                        column: x => x.customer_po_line_id,
                        principalTable: "customer_po_lines",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_proforma_invoice_lines_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_proforma_invoice_lines_products_product_id",
                        column: x => x.product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_proforma_invoice_lines_proforma_invoices_proforma_invoice_id",
                        column: x => x.proforma_invoice_id,
                        principalTable: "proforma_invoices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "pages",
                columns: new[] { "id", "group_id", "is_active", "is_implemented", "key", "name", "route", "sort_order" },
                values: new object[] { 61, 302, true, true, "proforma-invoices", "Proforma Invoices", "/sales/proforma-invoices", 5 });

            migrationBuilder.InsertData(
                table: "role_page_permissions",
                columns: new[] { "id", "can_delete", "can_read", "can_update", "can_write", "is_restricted", "is_visible", "organization_id", "page_id", "role_id", "updated_at", "updated_by_user_id" },
                values: new object[,]
                {
                    { 161, true, true, true, true, false, true, null, 61, 1, null, null },
                    { 261, false, true, true, true, false, true, null, 61, 2, null, null },
                    { 461, false, true, true, true, false, true, null, 61, 4, null, null }
                });

            migrationBuilder.CreateIndex(
                name: "ix_proforma_invoice_lines_customer_po_line_id",
                table: "proforma_invoice_lines",
                column: "customer_po_line_id");

            migrationBuilder.CreateIndex(
                name: "ix_proforma_invoice_lines_organization_id",
                table: "proforma_invoice_lines",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_proforma_invoice_lines_pi",
                table: "proforma_invoice_lines",
                column: "proforma_invoice_id");

            migrationBuilder.CreateIndex(
                name: "ix_proforma_invoice_lines_product_id",
                table: "proforma_invoice_lines",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ix_proforma_invoices_customer_id",
                table: "proforma_invoices",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_proforma_invoices_org_created",
                table: "proforma_invoices",
                columns: new[] { "organization_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_proforma_invoices_po",
                table: "proforma_invoices",
                column: "customer_po_id");

            migrationBuilder.CreateIndex(
                name: "ux_proforma_invoices_org_number",
                table: "proforma_invoices",
                columns: new[] { "organization_id", "number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "proforma_invoice_lines");

            migrationBuilder.DropTable(
                name: "proforma_invoices");

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 161);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 261);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 461);

            migrationBuilder.DeleteData(
                table: "pages",
                keyColumn: "id",
                keyValue: 61);
        }
    }
}
