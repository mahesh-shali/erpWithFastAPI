using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Erp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDebitNotes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "debited_amount",
                table: "purchase_bill_lines",
                type: "numeric(16,2)",
                precision: 16,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "returned_qty",
                table: "goods_receipt_lines",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "debit_notes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    vendor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    note_date = table.Column<DateOnly>(type: "date", nullable: false),
                    reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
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
                    table.PrimaryKey("pk_debit_notes", x => x.id);
                    table.CheckConstraint("ck_debit_notes_kind", "kind IN ('Rejection','Rate Difference')");
                    table.CheckConstraint("ck_debit_notes_status", "status IN ('Draft','Submitted','Cancelled')");
                    table.ForeignKey(
                        name: "fk_debit_notes_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_debit_notes_vendors_vendor_id",
                        column: x => x.vendor_id,
                        principalTable: "vendors",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "debit_note_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    debit_note_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    goods_receipt_line_id = table.Column<Guid>(type: "uuid", nullable: true),
                    purchase_bill_line_id = table.Column<Guid>(type: "uuid", nullable: true),
                    source_document_id = table.Column<Guid>(type: "uuid", nullable: false),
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
                    table.PrimaryKey("pk_debit_note_lines", x => x.id);
                    table.CheckConstraint("ck_debit_note_lines_quantity", "quantity > 0");
                    table.CheckConstraint("ck_debit_note_lines_source", "(goods_receipt_line_id IS NULL) <> (purchase_bill_line_id IS NULL)");
                    table.ForeignKey(
                        name: "fk_debit_note_lines_debit_notes_debit_note_id",
                        column: x => x.debit_note_id,
                        principalTable: "debit_notes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_debit_note_lines_goods_receipt_lines_goods_receipt_line_id",
                        column: x => x.goods_receipt_line_id,
                        principalTable: "goods_receipt_lines",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_debit_note_lines_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_debit_note_lines_products_product_id",
                        column: x => x.product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_debit_note_lines_purchase_bill_lines_purchase_bill_line_id",
                        column: x => x.purchase_bill_line_id,
                        principalTable: "purchase_bill_lines",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "pages",
                columns: new[] { "id", "group_id", "is_active", "is_implemented", "key", "name", "route", "sort_order" },
                values: new object[] { 56, 402, true, true, "debit-notes", "Debit Notes", "/purchase/debit-notes", 20 });

            migrationBuilder.InsertData(
                table: "role_page_permissions",
                columns: new[] { "id", "can_delete", "can_read", "can_update", "can_write", "is_restricted", "is_visible", "organization_id", "page_id", "role_id", "updated_at", "updated_by_user_id" },
                values: new object[,]
                {
                    { 156, true, true, true, true, false, true, null, 56, 1, null, null },
                    { 256, false, false, false, false, false, false, null, 56, 2, null, null },
                    { 456, false, true, true, true, false, true, null, 56, 4, null, null }
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_purchase_bill_lines_debited",
                table: "purchase_bill_lines",
                sql: "debited_amount >= 0 AND debited_amount <= amount");

            migrationBuilder.AddCheckConstraint(
                name: "ck_goods_receipt_lines_returned",
                table: "goods_receipt_lines",
                sql: "returned_qty >= 0 AND returned_qty <= rejected_qty");

            migrationBuilder.CreateIndex(
                name: "ix_debit_note_lines_goods_receipt_line_id",
                table: "debit_note_lines",
                column: "goods_receipt_line_id");

            migrationBuilder.CreateIndex(
                name: "ix_debit_note_lines_note",
                table: "debit_note_lines",
                column: "debit_note_id");

            migrationBuilder.CreateIndex(
                name: "ix_debit_note_lines_organization_id",
                table: "debit_note_lines",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_debit_note_lines_product_id",
                table: "debit_note_lines",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ix_debit_note_lines_purchase_bill_line_id",
                table: "debit_note_lines",
                column: "purchase_bill_line_id");

            migrationBuilder.CreateIndex(
                name: "ix_debit_note_lines_source",
                table: "debit_note_lines",
                column: "source_document_id");

            migrationBuilder.CreateIndex(
                name: "ix_debit_notes_org_created",
                table: "debit_notes",
                columns: new[] { "organization_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_debit_notes_vendor_id",
                table: "debit_notes",
                column: "vendor_id");

            migrationBuilder.CreateIndex(
                name: "ux_debit_notes_org_number",
                table: "debit_notes",
                columns: new[] { "organization_id", "number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "debit_note_lines");

            migrationBuilder.DropTable(
                name: "debit_notes");

            migrationBuilder.DropCheckConstraint(
                name: "ck_purchase_bill_lines_debited",
                table: "purchase_bill_lines");

            migrationBuilder.DropCheckConstraint(
                name: "ck_goods_receipt_lines_returned",
                table: "goods_receipt_lines");

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 156);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 256);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 456);

            migrationBuilder.DeleteData(
                table: "pages",
                keyColumn: "id",
                keyValue: 56);

            migrationBuilder.DropColumn(
                name: "debited_amount",
                table: "purchase_bill_lines");

            migrationBuilder.DropColumn(
                name: "returned_qty",
                table: "goods_receipt_lines");
        }
    }
}
