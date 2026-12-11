using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomerPoAmendments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "amendment_no",
                table: "customer_pos",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "customer_po_amendments",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_po_id = table.Column<Guid>(type: "uuid", nullable: false),
                    amendment_no = table.Column<int>(type: "integer", nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    previous = table.Column<string>(type: "jsonb", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    decided_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    decision_remarks = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customer_po_amendments", x => x.id);
                    table.CheckConstraint("ck_customer_po_amendments_no", "amendment_no > 0");
                    table.CheckConstraint("ck_customer_po_amendments_status", "status IN ('Pending', 'Authorized', 'Rejected')");
                    table.ForeignKey(
                        name: "fk_customer_po_amendments_customer_pos_customer_po_id",
                        column: x => x.customer_po_id,
                        principalTable: "customer_pos",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_customer_po_amendments_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_customer_po_amendments_organization_id",
                table: "customer_po_amendments",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ux_customer_po_amendments_po_no",
                table: "customer_po_amendments",
                columns: new[] { "customer_po_id", "amendment_no" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "customer_po_amendments");

            migrationBuilder.DropColumn(
                name: "amendment_no",
                table: "customer_pos");
        }
    }
}
