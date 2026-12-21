using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPlansAndGstDocuments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "city",
                table: "organizations",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "postal_code",
                table: "organizations",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "gsp_connections",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_encrypted = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    updated_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_gsp_connections", x => x.id);
                    table.ForeignKey(
                        name: "fk_gsp_connections_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "gst_documents",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sales_invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ack_no = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    registered_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    valid_until = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    signed_qr = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    transport = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    is_test = table.Column<bool>(type: "boolean", nullable: false),
                    requested_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    cancelled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    cancel_reason = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_gst_documents", x => x.id);
                    table.CheckConstraint("ck_gst_documents_kind", "kind IN ('E-Invoice', 'E-Way Bill')");
                    table.CheckConstraint("ck_gst_documents_number", "status NOT IN ('Generated', 'Cancelled') OR number IS NOT NULL");
                    table.CheckConstraint("ck_gst_documents_status", "status IN ('Pending', 'Generated', 'Failed', 'Cancelled')");
                    table.ForeignKey(
                        name: "fk_gst_documents_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_gst_documents_sales_invoices_sales_invoice_id",
                        column: x => x.sales_invoice_id,
                        principalTable: "sales_invoices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "plan_payments",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    plan = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    bundle = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    amount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    tax_amount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    total = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    period_days = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    provider = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    provider_link_id = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    payment_url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    provider_payment_id = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    paid_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    period_start = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    period_end = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_plan_payments", x => x.id);
                    table.CheckConstraint("ck_plan_payments_paid", "status <> 'Paid' OR (paid_at IS NOT NULL AND period_start IS NOT NULL AND period_end > period_start)");
                    table.CheckConstraint("ck_plan_payments_plan", "(plan = 'Pro' AND bundle IN ('gst-documents', 'gst-filing')) OR (plan = 'ProMax' AND bundle IS NULL)");
                    table.CheckConstraint("ck_plan_payments_status", "status IN ('Created', 'Paid', 'Expired')");
                    table.CheckConstraint("ck_plan_payments_total", "total > 0 AND total = amount + tax_amount AND period_days > 0");
                    table.ForeignKey(
                        name: "fk_plan_payments_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ux_gsp_connections_org",
                table: "gsp_connections",
                column: "organization_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_gst_documents_org",
                table: "gst_documents",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ux_gst_documents_live",
                table: "gst_documents",
                columns: new[] { "sales_invoice_id", "kind" },
                unique: true,
                filter: "status IN ('Pending', 'Generated')");

            migrationBuilder.CreateIndex(
                name: "ix_plan_payments_org_created",
                table: "plan_payments",
                columns: new[] { "organization_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ux_plan_payments_link",
                table: "plan_payments",
                column: "provider_link_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "gsp_connections");

            migrationBuilder.DropTable(
                name: "gst_documents");

            migrationBuilder.DropTable(
                name: "plan_payments");

            migrationBuilder.DropColumn(
                name: "city",
                table: "organizations");

            migrationBuilder.DropColumn(
                name: "postal_code",
                table: "organizations");
        }
    }
}
