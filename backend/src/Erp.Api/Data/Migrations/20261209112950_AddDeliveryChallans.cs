using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDeliveryChallans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "delivery_challan_id",
                table: "sales_invoices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "delivery_challan_line_id",
                table: "sales_invoice_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "dispatched_qty",
                table: "customer_po_lines",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "delivery_challans",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    customer_po_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    store_id = table.Column<Guid>(type: "uuid", nullable: false),
                    challan_date = table.Column<DateOnly>(type: "date", nullable: false),
                    vehicle_no = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    transporter = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    shipping_address = table.Column<string>(type: "character varying(800)", maxLength: 800, nullable: true),
                    remarks = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    total_value = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    submitted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    cancelled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_delivery_challans", x => x.id);
                    table.CheckConstraint("ck_delivery_challans_status", "status IN ('Draft','Submitted','Cancelled')");
                    table.ForeignKey(
                        name: "fk_delivery_challans_customer_pos_customer_po_id",
                        column: x => x.customer_po_id,
                        principalTable: "customer_pos",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_delivery_challans_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_delivery_challans_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_delivery_challans_stores_store_id",
                        column: x => x.store_id,
                        principalTable: "stores",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "delivery_challan_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    delivery_challan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    customer_po_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    cost_rate = table.Column<decimal>(type: "numeric(14,4)", precision: 14, scale: 4, nullable: false),
                    invoiced_qty = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_delivery_challan_lines", x => x.id);
                    table.CheckConstraint("ck_delivery_challan_lines_invoiced", "invoiced_qty >= 0 AND invoiced_qty <= quantity");
                    table.CheckConstraint("ck_delivery_challan_lines_quantity", "quantity > 0");
                    table.ForeignKey(
                        name: "fk_delivery_challan_lines_customer_po_lines_customer_po_line_id",
                        column: x => x.customer_po_line_id,
                        principalTable: "customer_po_lines",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_delivery_challan_lines_delivery_challans_delivery_challan_id",
                        column: x => x.delivery_challan_id,
                        principalTable: "delivery_challans",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_delivery_challan_lines_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_delivery_challan_lines_products_product_id",
                        column: x => x.product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.UpdateData(
                table: "pages",
                keyColumn: "id",
                keyValue: 30,
                column: "is_implemented",
                value: true);

            migrationBuilder.CreateIndex(
                name: "ix_sales_invoices_dc",
                table: "sales_invoices",
                column: "delivery_challan_id");

            migrationBuilder.CreateIndex(
                name: "ix_sales_invoice_lines_dc_line",
                table: "sales_invoice_lines",
                column: "delivery_challan_line_id");

            // Before challans, an invoice was the dispatch: what has been invoiced has also left.
            migrationBuilder.Sql("UPDATE customer_po_lines SET dispatched_qty = invoiced_qty WHERE dispatched_qty <> invoiced_qty;");

            migrationBuilder.AddCheckConstraint(
                name: "ck_customer_po_lines_dispatched",
                table: "customer_po_lines",
                sql: "dispatched_qty >= invoiced_qty AND dispatched_qty <= quantity");

            migrationBuilder.CreateIndex(
                name: "ix_delivery_challan_lines_dc",
                table: "delivery_challan_lines",
                column: "delivery_challan_id");

            migrationBuilder.CreateIndex(
                name: "ix_delivery_challan_lines_organization_id",
                table: "delivery_challan_lines",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_delivery_challan_lines_po_line",
                table: "delivery_challan_lines",
                column: "customer_po_line_id");

            migrationBuilder.CreateIndex(
                name: "ix_delivery_challan_lines_product_id",
                table: "delivery_challan_lines",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ix_delivery_challans_customer_id",
                table: "delivery_challans",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_delivery_challans_org_created",
                table: "delivery_challans",
                columns: new[] { "organization_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_delivery_challans_po",
                table: "delivery_challans",
                column: "customer_po_id");

            migrationBuilder.CreateIndex(
                name: "ix_delivery_challans_store_id",
                table: "delivery_challans",
                column: "store_id");

            migrationBuilder.CreateIndex(
                name: "ux_delivery_challans_org_number",
                table: "delivery_challans",
                columns: new[] { "organization_id", "number" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_sales_invoice_lines_delivery_challan_lines_delivery_challan",
                table: "sales_invoice_lines",
                column: "delivery_challan_line_id",
                principalTable: "delivery_challan_lines",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_sales_invoices_delivery_challans_delivery_challan_id",
                table: "sales_invoices",
                column: "delivery_challan_id",
                principalTable: "delivery_challans",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_sales_invoice_lines_delivery_challan_lines_delivery_challan",
                table: "sales_invoice_lines");

            migrationBuilder.DropForeignKey(
                name: "fk_sales_invoices_delivery_challans_delivery_challan_id",
                table: "sales_invoices");

            migrationBuilder.DropTable(
                name: "delivery_challan_lines");

            migrationBuilder.DropTable(
                name: "delivery_challans");

            migrationBuilder.DropIndex(
                name: "ix_sales_invoices_dc",
                table: "sales_invoices");

            migrationBuilder.DropIndex(
                name: "ix_sales_invoice_lines_dc_line",
                table: "sales_invoice_lines");

            migrationBuilder.DropCheckConstraint(
                name: "ck_customer_po_lines_dispatched",
                table: "customer_po_lines");

            migrationBuilder.DropColumn(
                name: "delivery_challan_id",
                table: "sales_invoices");

            migrationBuilder.DropColumn(
                name: "delivery_challan_line_id",
                table: "sales_invoice_lines");

            migrationBuilder.DropColumn(
                name: "dispatched_qty",
                table: "customer_po_lines");

            migrationBuilder.UpdateData(
                table: "pages",
                keyColumn: "id",
                keyValue: 30,
                column: "is_implemented",
                value: false);
        }
    }
}
