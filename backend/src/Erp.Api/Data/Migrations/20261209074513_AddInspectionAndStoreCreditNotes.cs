using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Erp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddInspectionAndStoreCreditNotes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "inspected_at",
                table: "goods_receipts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "inspected_by_user_id",
                table: "goods_receipts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "inspection_remarks",
                table: "goods_receipts",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "inspection_status",
                table: "goods_receipts",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Pending");

            migrationBuilder.AddColumn<int>(
                name: "accepted_qty",
                table: "goods_receipt_lines",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "credited_qty",
                table: "goods_receipt_lines",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "rejected_qty",
                table: "goods_receipt_lines",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "rejection_reason",
                table: "goods_receipt_lines",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "store_credit_notes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    goods_receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    vendor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    store_id = table.Column<Guid>(type: "uuid", nullable: false),
                    scn_date = table.Column<DateOnly>(type: "date", nullable: false),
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
                    table.PrimaryKey("pk_store_credit_notes", x => x.id);
                    table.CheckConstraint("ck_store_credit_notes_status", "status IN ('Draft','Submitted','Cancelled')");
                    table.ForeignKey(
                        name: "fk_store_credit_notes_goods_receipts_goods_receipt_id",
                        column: x => x.goods_receipt_id,
                        principalTable: "goods_receipts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_store_credit_notes_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_store_credit_notes_stores_store_id",
                        column: x => x.store_id,
                        principalTable: "stores",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_store_credit_notes_vendors_vendor_id",
                        column: x => x.vendor_id,
                        principalTable: "vendors",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "store_credit_note_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    store_credit_note_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    goods_receipt_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    rate = table.Column<decimal>(type: "numeric(14,4)", precision: 14, scale: 4, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_store_credit_note_lines", x => x.id);
                    table.CheckConstraint("ck_store_credit_note_lines_quantity", "quantity > 0");
                    table.ForeignKey(
                        name: "fk_store_credit_note_lines_goods_receipt_lines_goods_receipt_l",
                        column: x => x.goods_receipt_line_id,
                        principalTable: "goods_receipt_lines",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_store_credit_note_lines_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_store_credit_note_lines_products_product_id",
                        column: x => x.product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_store_credit_note_lines_store_credit_notes_store_credit_not",
                        column: x => x.store_credit_note_id,
                        principalTable: "store_credit_notes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.UpdateData(
                table: "pages",
                keyColumn: "id",
                keyValue: 20,
                column: "is_implemented",
                value: true);

            migrationBuilder.InsertData(
                table: "pages",
                columns: new[] { "id", "group_id", "is_active", "is_implemented", "key", "name", "route", "sort_order" },
                values: new object[] { 55, 404, true, true, "store-credit-notes", "Store Credit Notes", "/purchase/store-credit-notes", 20 });

            migrationBuilder.InsertData(
                table: "role_page_permissions",
                columns: new[] { "id", "can_delete", "can_read", "can_update", "can_write", "is_restricted", "is_visible", "organization_id", "page_id", "role_id", "updated_at", "updated_by_user_id" },
                values: new object[,]
                {
                    { 155, true, true, true, true, false, true, null, 55, 1, null, null },
                    { 255, false, false, false, false, false, false, null, 55, 2, null, null },
                    { 455, false, true, true, true, false, true, null, 55, 4, null, null }
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_goods_receipts_inspection_status",
                table: "goods_receipts",
                sql: "inspection_status IN ('Pending','Inspected')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_goods_receipt_lines_credited",
                table: "goods_receipt_lines",
                sql: "credited_qty >= 0 AND credited_qty <= accepted_qty");

            migrationBuilder.AddCheckConstraint(
                name: "ck_goods_receipt_lines_inspection",
                table: "goods_receipt_lines",
                sql: "accepted_qty >= 0 AND rejected_qty >= 0 AND accepted_qty + rejected_qty <= quantity");

            migrationBuilder.CreateIndex(
                name: "ix_store_credit_note_lines_grn_line",
                table: "store_credit_note_lines",
                column: "goods_receipt_line_id");

            migrationBuilder.CreateIndex(
                name: "ix_store_credit_note_lines_organization_id",
                table: "store_credit_note_lines",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_store_credit_note_lines_product_id",
                table: "store_credit_note_lines",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ix_store_credit_note_lines_scn",
                table: "store_credit_note_lines",
                column: "store_credit_note_id");

            migrationBuilder.CreateIndex(
                name: "ix_store_credit_notes_grn",
                table: "store_credit_notes",
                column: "goods_receipt_id");

            migrationBuilder.CreateIndex(
                name: "ix_store_credit_notes_org_created",
                table: "store_credit_notes",
                columns: new[] { "organization_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_store_credit_notes_store_id",
                table: "store_credit_notes",
                column: "store_id");

            migrationBuilder.CreateIndex(
                name: "ix_store_credit_notes_vendor_id",
                table: "store_credit_notes",
                column: "vendor_id");

            migrationBuilder.CreateIndex(
                name: "ux_store_credit_notes_org_number",
                table: "store_credit_notes",
                columns: new[] { "organization_id", "number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "store_credit_note_lines");

            migrationBuilder.DropTable(
                name: "store_credit_notes");

            migrationBuilder.DropCheckConstraint(
                name: "ck_goods_receipts_inspection_status",
                table: "goods_receipts");

            migrationBuilder.DropCheckConstraint(
                name: "ck_goods_receipt_lines_credited",
                table: "goods_receipt_lines");

            migrationBuilder.DropCheckConstraint(
                name: "ck_goods_receipt_lines_inspection",
                table: "goods_receipt_lines");

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 155);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 255);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 455);

            migrationBuilder.DeleteData(
                table: "pages",
                keyColumn: "id",
                keyValue: 55);

            migrationBuilder.DropColumn(
                name: "inspected_at",
                table: "goods_receipts");

            migrationBuilder.DropColumn(
                name: "inspected_by_user_id",
                table: "goods_receipts");

            migrationBuilder.DropColumn(
                name: "inspection_remarks",
                table: "goods_receipts");

            migrationBuilder.DropColumn(
                name: "inspection_status",
                table: "goods_receipts");

            migrationBuilder.DropColumn(
                name: "accepted_qty",
                table: "goods_receipt_lines");

            migrationBuilder.DropColumn(
                name: "credited_qty",
                table: "goods_receipt_lines");

            migrationBuilder.DropColumn(
                name: "rejected_qty",
                table: "goods_receipt_lines");

            migrationBuilder.DropColumn(
                name: "rejection_reason",
                table: "goods_receipt_lines");

            migrationBuilder.UpdateData(
                table: "pages",
                keyColumn: "id",
                keyValue: 20,
                column: "is_implemented",
                value: false);
        }
    }
}
