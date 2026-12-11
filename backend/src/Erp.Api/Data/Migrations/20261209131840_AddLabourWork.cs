using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Erp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddLabourWork : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "labour_work_orders",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    received_date = table.Column<DateOnly>(type: "date", nullable: false),
                    customer_dc_no = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    customer_dc_date = table.Column<DateOnly>(type: "date", nullable: true),
                    customer_po_ref = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    store_id = table.Column<Guid>(type: "uuid", nullable: false),
                    remarks = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    submitted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    completed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    cancelled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_labour_work_orders", x => x.id);
                    table.CheckConstraint("ck_labour_work_orders_status", "status IN ('Draft','Submitted','Completed','Cancelled')");
                    table.ForeignKey(
                        name: "fk_labour_work_orders_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_labour_work_orders_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_labour_work_orders_stores_store_id",
                        column: x => x.store_id,
                        principalTable: "stores",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "labour_challans",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    labour_work_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    challan_date = table.Column<DateOnly>(type: "date", nullable: false),
                    vehicle_no = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    remarks = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    submitted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    cancelled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_labour_challans", x => x.id);
                    table.CheckConstraint("ck_labour_challans_status", "status IN ('Draft','Submitted','Cancelled')");
                    table.ForeignKey(
                        name: "fk_labour_challans_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_labour_challans_labour_work_orders_labour_work_order_id",
                        column: x => x.labour_work_order_id,
                        principalTable: "labour_work_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_labour_challans_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "labour_work_order_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    labour_work_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    process = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    rate = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    tax_rate = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    sac_code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    returned_qty = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_labour_work_order_lines", x => x.id);
                    table.CheckConstraint("ck_labour_work_order_lines_qty", "quantity > 0 AND returned_qty >= 0 AND returned_qty <= quantity");
                    table.CheckConstraint("ck_labour_work_order_lines_rates", "rate >= 0 AND tax_rate >= 0 AND tax_rate <= 100");
                    table.ForeignKey(
                        name: "fk_labour_work_order_lines_labour_work_orders_labour_work_orde",
                        column: x => x.labour_work_order_id,
                        principalTable: "labour_work_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_labour_work_order_lines_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_labour_work_order_lines_products_product_id",
                        column: x => x.product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "labour_invoices",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    labour_challan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    invoice_date = table.Column<DateOnly>(type: "date", nullable: false),
                    due_date = table.Column<DateOnly>(type: "date", nullable: false),
                    billing_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    billing_address = table.Column<string>(type: "character varying(800)", maxLength: 800, nullable: true),
                    billing_tax_id = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    billing_state = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    remarks = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    sub_total = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    tax_total = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    round_off = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    grand_total = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    submitted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    cancelled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_labour_invoices", x => x.id);
                    table.CheckConstraint("ck_labour_invoices_status", "status IN ('Draft','Submitted','Cancelled')");
                    table.ForeignKey(
                        name: "fk_labour_invoices_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_labour_invoices_labour_challans_labour_challan_id",
                        column: x => x.labour_challan_id,
                        principalTable: "labour_challans",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_labour_invoices_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "labour_challan_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    labour_challan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    labour_work_order_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    invoiced_qty = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_labour_challan_lines", x => x.id);
                    table.CheckConstraint("ck_labour_challan_lines_qty", "quantity > 0 AND invoiced_qty >= 0 AND invoiced_qty <= quantity");
                    table.ForeignKey(
                        name: "fk_labour_challan_lines_labour_challans_labour_challan_id",
                        column: x => x.labour_challan_id,
                        principalTable: "labour_challans",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_labour_challan_lines_labour_work_order_lines_labour_work_or",
                        column: x => x.labour_work_order_line_id,
                        principalTable: "labour_work_order_lines",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_labour_challan_lines_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_labour_challan_lines_products_product_id",
                        column: x => x.product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "labour_invoice_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    labour_invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    labour_challan_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    process = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    sac_code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    rate = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    tax_rate = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    tax_amount = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    total = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_labour_invoice_lines", x => x.id);
                    table.CheckConstraint("ck_labour_invoice_lines_quantity", "quantity > 0");
                    table.CheckConstraint("ck_labour_invoice_lines_rates", "rate >= 0 AND tax_rate >= 0 AND tax_rate <= 100");
                    table.ForeignKey(
                        name: "fk_labour_invoice_lines_labour_challan_lines_labour_challan_li",
                        column: x => x.labour_challan_line_id,
                        principalTable: "labour_challan_lines",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_labour_invoice_lines_labour_invoices_labour_invoice_id",
                        column: x => x.labour_invoice_id,
                        principalTable: "labour_invoices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_labour_invoice_lines_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_labour_invoice_lines_products_product_id",
                        column: x => x.product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.UpdateData(
                table: "pages",
                keyColumn: "id",
                keyValue: 28,
                column: "is_implemented",
                value: true);

            migrationBuilder.UpdateData(
                table: "pages",
                keyColumn: "id",
                keyValue: 29,
                column: "is_implemented",
                value: true);

            migrationBuilder.InsertData(
                table: "pages",
                columns: new[] { "id", "group_id", "is_active", "is_implemented", "key", "name", "route", "sort_order" },
                values: new object[] { 64, 303, true, true, "labour-challans", "Labour Delivery Challans", "/sales/labour-challans", 15 });

            migrationBuilder.UpdateData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 228,
                columns: new[] { "can_read", "can_update", "can_write", "is_visible" },
                values: new object[] { true, true, true, true });

            migrationBuilder.InsertData(
                table: "role_page_permissions",
                columns: new[] { "id", "can_delete", "can_read", "can_update", "can_write", "is_restricted", "is_visible", "organization_id", "page_id", "role_id", "updated_at", "updated_by_user_id" },
                values: new object[,]
                {
                    { 164, true, true, true, true, false, true, null, 64, 1, null, null },
                    { 264, false, true, true, true, false, true, null, 64, 2, null, null },
                    { 464, false, true, true, true, false, true, null, 64, 4, null, null }
                });

            migrationBuilder.CreateIndex(
                name: "ix_labour_challan_lines_challan",
                table: "labour_challan_lines",
                column: "labour_challan_id");

            migrationBuilder.CreateIndex(
                name: "ix_labour_challan_lines_order_line",
                table: "labour_challan_lines",
                column: "labour_work_order_line_id");

            migrationBuilder.CreateIndex(
                name: "ix_labour_challan_lines_organization_id",
                table: "labour_challan_lines",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_labour_challan_lines_product_id",
                table: "labour_challan_lines",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ix_labour_challans_customer_id",
                table: "labour_challans",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_labour_challans_labour_work_order_id",
                table: "labour_challans",
                column: "labour_work_order_id");

            migrationBuilder.CreateIndex(
                name: "ix_labour_challans_org_created",
                table: "labour_challans",
                columns: new[] { "organization_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ux_labour_challans_org_number",
                table: "labour_challans",
                columns: new[] { "organization_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_labour_invoice_lines_invoice",
                table: "labour_invoice_lines",
                column: "labour_invoice_id");

            migrationBuilder.CreateIndex(
                name: "ix_labour_invoice_lines_labour_challan_line_id",
                table: "labour_invoice_lines",
                column: "labour_challan_line_id");

            migrationBuilder.CreateIndex(
                name: "ix_labour_invoice_lines_organization_id",
                table: "labour_invoice_lines",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_labour_invoice_lines_product_id",
                table: "labour_invoice_lines",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ix_labour_invoices_customer_id",
                table: "labour_invoices",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_labour_invoices_labour_challan_id",
                table: "labour_invoices",
                column: "labour_challan_id");

            migrationBuilder.CreateIndex(
                name: "ix_labour_invoices_org_created",
                table: "labour_invoices",
                columns: new[] { "organization_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ux_labour_invoices_org_number",
                table: "labour_invoices",
                columns: new[] { "organization_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_labour_work_order_lines_order",
                table: "labour_work_order_lines",
                column: "labour_work_order_id");

            migrationBuilder.CreateIndex(
                name: "ix_labour_work_order_lines_organization_id",
                table: "labour_work_order_lines",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_labour_work_order_lines_product_id",
                table: "labour_work_order_lines",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ix_labour_work_orders_customer_id",
                table: "labour_work_orders",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_labour_work_orders_org_created",
                table: "labour_work_orders",
                columns: new[] { "organization_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_labour_work_orders_store_id",
                table: "labour_work_orders",
                column: "store_id");

            migrationBuilder.CreateIndex(
                name: "ux_labour_work_orders_org_number",
                table: "labour_work_orders",
                columns: new[] { "organization_id", "number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "labour_invoice_lines");

            migrationBuilder.DropTable(
                name: "labour_challan_lines");

            migrationBuilder.DropTable(
                name: "labour_invoices");

            migrationBuilder.DropTable(
                name: "labour_work_order_lines");

            migrationBuilder.DropTable(
                name: "labour_challans");

            migrationBuilder.DropTable(
                name: "labour_work_orders");

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 164);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 264);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 464);

            migrationBuilder.DeleteData(
                table: "pages",
                keyColumn: "id",
                keyValue: 64);

            migrationBuilder.UpdateData(
                table: "pages",
                keyColumn: "id",
                keyValue: 28,
                column: "is_implemented",
                value: false);

            migrationBuilder.UpdateData(
                table: "pages",
                keyColumn: "id",
                keyValue: 29,
                column: "is_implemented",
                value: false);

            migrationBuilder.UpdateData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 228,
                columns: new[] { "can_read", "can_update", "can_write", "is_visible" },
                values: new object[] { false, false, false, false });
        }
    }
}
