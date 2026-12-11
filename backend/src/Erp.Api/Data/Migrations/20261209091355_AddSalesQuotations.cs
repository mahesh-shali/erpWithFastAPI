using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Erp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSalesQuotations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "quotation_id",
                table: "customer_pos",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "sales_quotations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quote_date = table.Column<DateOnly>(type: "date", nullable: false),
                    valid_until = table.Column<DateOnly>(type: "date", nullable: true),
                    enquiry_ref = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    payment_terms = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    delivery_terms = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    remarks = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    lost_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    approval_status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    approved_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    approved_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    approval_remarks = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    sub_total = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    tax_total = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    grand_total = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    closed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sales_quotations", x => x.id);
                    table.CheckConstraint("ck_sales_quotations_approval", "approval_status IN ('Pending','Authorized','Rejected')");
                    table.CheckConstraint("ck_sales_quotations_status", "status IN ('Open','Won','Lost')");
                    table.ForeignKey(
                        name: "fk_sales_quotations_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_sales_quotations_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "sales_quotation_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sales_quotation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    rate = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    tax_rate = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    tax_amount = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sales_quotation_lines", x => x.id);
                    table.CheckConstraint("ck_sales_quotation_lines_quantity", "quantity > 0");
                    table.CheckConstraint("ck_sales_quotation_lines_rate", "rate >= 0 AND tax_rate >= 0 AND tax_rate <= 100");
                    table.ForeignKey(
                        name: "fk_sales_quotation_lines_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_sales_quotation_lines_products_product_id",
                        column: x => x.product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_sales_quotation_lines_sales_quotations_sales_quotation_id",
                        column: x => x.sales_quotation_id,
                        principalTable: "sales_quotations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "pages",
                columns: new[] { "id", "group_id", "is_active", "is_implemented", "key", "name", "route", "sort_order" },
                values: new object[] { 57, 301, true, true, "quotations", "Quotations", "/sales/quotations", 3 });

            migrationBuilder.InsertData(
                table: "role_page_permissions",
                columns: new[] { "id", "can_delete", "can_read", "can_update", "can_write", "is_restricted", "is_visible", "organization_id", "page_id", "role_id", "updated_at", "updated_by_user_id" },
                values: new object[,]
                {
                    { 157, true, true, true, true, false, true, null, 57, 1, null, null },
                    { 257, false, true, true, true, false, true, null, 57, 2, null, null },
                    { 457, false, true, true, true, false, true, null, 57, 4, null, null }
                });

            migrationBuilder.CreateIndex(
                name: "ix_customer_pos_quotation",
                table: "customer_pos",
                column: "quotation_id");

            migrationBuilder.CreateIndex(
                name: "ix_sales_quotation_lines_organization_id",
                table: "sales_quotation_lines",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_sales_quotation_lines_product_id",
                table: "sales_quotation_lines",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ix_sales_quotation_lines_quotation",
                table: "sales_quotation_lines",
                column: "sales_quotation_id");

            migrationBuilder.CreateIndex(
                name: "ix_sales_quotations_customer_id",
                table: "sales_quotations",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_sales_quotations_org_approval",
                table: "sales_quotations",
                columns: new[] { "organization_id", "approval_status" });

            migrationBuilder.CreateIndex(
                name: "ix_sales_quotations_org_created",
                table: "sales_quotations",
                columns: new[] { "organization_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_sales_quotations_org_customer",
                table: "sales_quotations",
                columns: new[] { "organization_id", "customer_id" });

            migrationBuilder.CreateIndex(
                name: "ux_sales_quotations_org_number",
                table: "sales_quotations",
                columns: new[] { "organization_id", "number" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_customer_pos_sales_quotations_quotation_id",
                table: "customer_pos",
                column: "quotation_id",
                principalTable: "sales_quotations",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_customer_pos_sales_quotations_quotation_id",
                table: "customer_pos");

            migrationBuilder.DropTable(
                name: "sales_quotation_lines");

            migrationBuilder.DropTable(
                name: "sales_quotations");

            migrationBuilder.DropIndex(
                name: "ix_customer_pos_quotation",
                table: "customer_pos");

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 157);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 257);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 457);

            migrationBuilder.DeleteData(
                table: "pages",
                keyColumn: "id",
                keyValue: 57);

            migrationBuilder.DropColumn(
                name: "quotation_id",
                table: "customer_pos");
        }
    }
}
