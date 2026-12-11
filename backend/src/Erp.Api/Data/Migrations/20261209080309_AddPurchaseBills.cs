using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPurchaseBills : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "billed_qty",
                table: "goods_receipt_lines",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "purchase_bills",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    vendor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bill_date = table.Column<DateOnly>(type: "date", nullable: false),
                    vendor_invoice_no = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    vendor_invoice_date = table.Column<DateOnly>(type: "date", nullable: false),
                    due_date = table.Column<DateOnly>(type: "date", nullable: true),
                    remarks = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    gross_total = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    discount_total = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    sub_total = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    freight = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    packing_forwarding = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    insurance = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    tax_total = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    other_charges = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    round_off = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    grand_total = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    submitted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    cancelled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_purchase_bills", x => x.id);
                    table.CheckConstraint("ck_purchase_bills_charges", "freight >= 0 AND packing_forwarding >= 0 AND insurance >= 0 AND other_charges >= 0");
                    table.CheckConstraint("ck_purchase_bills_status", "status IN ('Draft','Submitted','Cancelled')");
                    table.ForeignKey(
                        name: "fk_purchase_bills_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_purchase_bills_vendors_vendor_id",
                        column: x => x.vendor_id,
                        principalTable: "vendors",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "purchase_bill_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    purchase_bill_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    goods_receipt_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    goods_receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    purchase_order_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    rate = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    discount_percent = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    tax_rate = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    tax_amount = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_purchase_bill_lines", x => x.id);
                    table.CheckConstraint("ck_purchase_bill_lines_quantity", "quantity > 0");
                    table.ForeignKey(
                        name: "fk_purchase_bill_lines_goods_receipt_lines_goods_receipt_line_",
                        column: x => x.goods_receipt_line_id,
                        principalTable: "goods_receipt_lines",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_purchase_bill_lines_goods_receipts_goods_receipt_id",
                        column: x => x.goods_receipt_id,
                        principalTable: "goods_receipts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_purchase_bill_lines_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_purchase_bill_lines_products_product_id",
                        column: x => x.product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_purchase_bill_lines_purchase_bills_purchase_bill_id",
                        column: x => x.purchase_bill_id,
                        principalTable: "purchase_bills",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_purchase_bill_lines_purchase_order_lines_purchase_order_lin",
                        column: x => x.purchase_order_line_id,
                        principalTable: "purchase_order_lines",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.UpdateData(
                table: "pages",
                keyColumn: "id",
                keyValue: 15,
                column: "is_implemented",
                value: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_goods_receipt_lines_billed",
                table: "goods_receipt_lines",
                sql: "billed_qty >= 0 AND billed_qty <= accepted_qty");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_bill_lines_bill",
                table: "purchase_bill_lines",
                column: "purchase_bill_id");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_bill_lines_grn",
                table: "purchase_bill_lines",
                column: "goods_receipt_id");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_bill_lines_grn_line",
                table: "purchase_bill_lines",
                column: "goods_receipt_line_id");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_bill_lines_organization_id",
                table: "purchase_bill_lines",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_bill_lines_product_id",
                table: "purchase_bill_lines",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_bill_lines_purchase_order_line_id",
                table: "purchase_bill_lines",
                column: "purchase_order_line_id");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_bills_org_created",
                table: "purchase_bills",
                columns: new[] { "organization_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_purchase_bills_vendor_invoice",
                table: "purchase_bills",
                columns: new[] { "vendor_id", "vendor_invoice_no" });

            migrationBuilder.CreateIndex(
                name: "ux_purchase_bills_org_number",
                table: "purchase_bills",
                columns: new[] { "organization_id", "number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "purchase_bill_lines");

            migrationBuilder.DropTable(
                name: "purchase_bills");

            migrationBuilder.DropCheckConstraint(
                name: "ck_goods_receipt_lines_billed",
                table: "goods_receipt_lines");

            migrationBuilder.DropColumn(
                name: "billed_qty",
                table: "goods_receipt_lines");

            migrationBuilder.UpdateData(
                table: "pages",
                keyColumn: "id",
                keyValue: 15,
                column: "is_implemented",
                value: false);
        }
    }
}
