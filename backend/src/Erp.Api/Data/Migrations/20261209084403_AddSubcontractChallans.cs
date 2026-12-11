using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSubcontractChallans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "subcontract_challans",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    purchase_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    vendor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    store_id = table.Column<Guid>(type: "uuid", nullable: false),
                    challan_date = table.Column<DateOnly>(type: "date", nullable: false),
                    vehicle_no = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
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
                    table.PrimaryKey("pk_subcontract_challans", x => x.id);
                    table.CheckConstraint("ck_subcontract_challans_status", "status IN ('Draft','Submitted','Cancelled')");
                    table.ForeignKey(
                        name: "fk_subcontract_challans_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_subcontract_challans_purchase_orders_purchase_order_id",
                        column: x => x.purchase_order_id,
                        principalTable: "purchase_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_subcontract_challans_stores_store_id",
                        column: x => x.store_id,
                        principalTable: "stores",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_subcontract_challans_vendors_vendor_id",
                        column: x => x.vendor_id,
                        principalTable: "vendors",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "subcontract_challan_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    subcontract_challan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    purchase_order_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    rate = table.Column<decimal>(type: "numeric(14,4)", precision: 14, scale: 4, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    remarks = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_subcontract_challan_lines", x => x.id);
                    table.CheckConstraint("ck_subcontract_challan_lines_quantity", "quantity > 0");
                    table.ForeignKey(
                        name: "fk_subcontract_challan_lines_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_subcontract_challan_lines_products_product_id",
                        column: x => x.product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_subcontract_challan_lines_purchase_order_lines_purchase_ord",
                        column: x => x.purchase_order_line_id,
                        principalTable: "purchase_order_lines",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_subcontract_challan_lines_subcontract_challans_subcontract_",
                        column: x => x.subcontract_challan_id,
                        principalTable: "subcontract_challans",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.UpdateData(
                table: "pages",
                keyColumn: "id",
                keyValue: 31,
                column: "is_implemented",
                value: true);

            migrationBuilder.UpdateData(
                table: "pages",
                keyColumn: "id",
                keyValue: 32,
                column: "is_implemented",
                value: true);

            migrationBuilder.CreateIndex(
                name: "ix_subcontract_challan_lines_challan",
                table: "subcontract_challan_lines",
                column: "subcontract_challan_id");

            migrationBuilder.CreateIndex(
                name: "ix_subcontract_challan_lines_organization_id",
                table: "subcontract_challan_lines",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_subcontract_challan_lines_po_line",
                table: "subcontract_challan_lines",
                column: "purchase_order_line_id");

            migrationBuilder.CreateIndex(
                name: "ix_subcontract_challan_lines_product_id",
                table: "subcontract_challan_lines",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ix_subcontract_challans_org_created",
                table: "subcontract_challans",
                columns: new[] { "organization_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_subcontract_challans_po",
                table: "subcontract_challans",
                column: "purchase_order_id");

            migrationBuilder.CreateIndex(
                name: "ix_subcontract_challans_store_id",
                table: "subcontract_challans",
                column: "store_id");

            migrationBuilder.CreateIndex(
                name: "ix_subcontract_challans_vendor_id",
                table: "subcontract_challans",
                column: "vendor_id");

            migrationBuilder.CreateIndex(
                name: "ux_subcontract_challans_org_number",
                table: "subcontract_challans",
                columns: new[] { "organization_id", "number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "subcontract_challan_lines");

            migrationBuilder.DropTable(
                name: "subcontract_challans");

            migrationBuilder.UpdateData(
                table: "pages",
                keyColumn: "id",
                keyValue: 31,
                column: "is_implemented",
                value: false);

            migrationBuilder.UpdateData(
                table: "pages",
                keyColumn: "id",
                keyValue: 32,
                column: "is_implemented",
                value: false);
        }
    }
}
