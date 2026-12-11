using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddBillsOfMaterials : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "boms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    output_quantity = table.Column<decimal>(type: "numeric(12,4)", precision: 12, scale: 4, nullable: false),
                    remarks = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    activated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    obsoleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_boms", x => x.id);
                    table.CheckConstraint("ck_boms_output_quantity", "output_quantity > 0");
                    table.CheckConstraint("ck_boms_revision", "revision > 0");
                    table.CheckConstraint("ck_boms_status", "status IN ('Draft', 'Active', 'Obsolete')");
                    table.ForeignKey(
                        name: "fk_boms_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_boms_products_product_id",
                        column: x => x.product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "bom_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bom_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(12,4)", precision: 12, scale: 4, nullable: false),
                    scrap_percent = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    remarks = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bom_lines", x => x.id);
                    table.CheckConstraint("ck_bom_lines_quantity", "quantity > 0");
                    table.CheckConstraint("ck_bom_lines_scrap", "scrap_percent >= 0 AND scrap_percent < 100");
                    table.ForeignKey(
                        name: "fk_bom_lines_boms_bom_id",
                        column: x => x.bom_id,
                        principalTable: "boms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_bom_lines_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_bom_lines_products_product_id",
                        column: x => x.product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "bom_operations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bom_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    process_id = table.Column<Guid>(type: "uuid", nullable: false),
                    setup_minutes = table.Column<decimal>(type: "numeric(8,2)", precision: 8, scale: 2, nullable: false),
                    cycle_minutes = table.Column<decimal>(type: "numeric(8,2)", precision: 8, scale: 2, nullable: false),
                    remarks = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bom_operations", x => x.id);
                    table.CheckConstraint("ck_bom_operations_minutes", "setup_minutes >= 0 AND cycle_minutes >= 0");
                    table.CheckConstraint("ck_bom_operations_sequence", "sequence > 0");
                    table.ForeignKey(
                        name: "fk_bom_operations_boms_bom_id",
                        column: x => x.bom_id,
                        principalTable: "boms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_bom_operations_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_bom_operations_processes_process_id",
                        column: x => x.process_id,
                        principalTable: "processes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.UpdateData(
                table: "pages",
                keyColumn: "id",
                keyValue: 36,
                column: "is_implemented",
                value: true);

            migrationBuilder.UpdateData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 236,
                columns: new[] { "can_read", "is_visible" },
                values: new object[] { true, true });

            migrationBuilder.CreateIndex(
                name: "ix_bom_lines_organization_id",
                table: "bom_lines",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_bom_lines_product",
                table: "bom_lines",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ux_bom_lines_bom_product",
                table: "bom_lines",
                columns: new[] { "bom_id", "product_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bom_operations_organization_id",
                table: "bom_operations",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_bom_operations_process",
                table: "bom_operations",
                column: "process_id");

            migrationBuilder.CreateIndex(
                name: "ux_bom_operations_bom_sequence",
                table: "bom_operations",
                columns: new[] { "bom_id", "sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_boms_active_product",
                table: "boms",
                column: "product_id",
                unique: true,
                filter: "status = 'Active'");

            migrationBuilder.CreateIndex(
                name: "ux_boms_org_product_revision",
                table: "boms",
                columns: new[] { "organization_id", "product_id", "revision" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bom_lines");

            migrationBuilder.DropTable(
                name: "bom_operations");

            migrationBuilder.DropTable(
                name: "boms");

            migrationBuilder.UpdateData(
                table: "pages",
                keyColumn: "id",
                keyValue: 36,
                column: "is_implemented",
                value: false);

            migrationBuilder.UpdateData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 236,
                columns: new[] { "can_read", "is_visible" },
                values: new object[] { false, false });
        }
    }
}
