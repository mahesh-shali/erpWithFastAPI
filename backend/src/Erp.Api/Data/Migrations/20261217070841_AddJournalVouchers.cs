using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddJournalVouchers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "journal_vouchers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    narration = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    total = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    cancelled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_journal_vouchers", x => x.id);
                    table.CheckConstraint("ck_journal_vouchers_status", "status IN ('Submitted','Cancelled')");
                    table.CheckConstraint("ck_journal_vouchers_total", "total > 0");
                    table.ForeignKey(
                        name: "fk_journal_vouchers_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ledger_accounts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ledger_group = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ledger_accounts", x => x.id);
                    table.CheckConstraint("ck_ledger_accounts_group", "ledger_group IN ('Capital Account','Reserves & Surplus','Loans (Liability)','Current Liabilities','Provisions','Duties & Taxes','Fixed Assets','Investments','Current Assets','Deposits (Asset)','Loans & Advances (Asset)','Sales Accounts','Purchase Accounts','Direct Expenses','Direct Incomes','Indirect Incomes','Indirect Expenses')");
                    table.ForeignKey(
                        name: "fk_ledger_accounts_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "journal_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    journal_voucher_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    vendor_id = table.Column<Guid>(type: "uuid", nullable: true),
                    ledger_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    account_key = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    debit = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    credit = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_journal_lines", x => x.id);
                    table.CheckConstraint("ck_journal_lines_amount", "debit >= 0 AND credit >= 0 AND (debit = 0) <> (credit = 0)");
                    table.CheckConstraint("ck_journal_lines_ledger", "num_nonnulls(customer_id, vendor_id, ledger_account_id, account_key) = 1");
                    table.ForeignKey(
                        name: "fk_journal_lines_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_journal_lines_journal_vouchers_journal_voucher_id",
                        column: x => x.journal_voucher_id,
                        principalTable: "journal_vouchers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_journal_lines_ledger_accounts_ledger_account_id",
                        column: x => x.ledger_account_id,
                        principalTable: "ledger_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_journal_lines_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_journal_lines_vendors_vendor_id",
                        column: x => x.vendor_id,
                        principalTable: "vendors",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.UpdateData(
                table: "pages",
                keyColumn: "id",
                keyValue: 37,
                column: "is_implemented",
                value: true);

            migrationBuilder.CreateIndex(
                name: "ix_journal_lines_customer_id",
                table: "journal_lines",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_journal_lines_ledger_account_id",
                table: "journal_lines",
                column: "ledger_account_id");

            migrationBuilder.CreateIndex(
                name: "ix_journal_lines_organization_id",
                table: "journal_lines",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_journal_lines_vendor_id",
                table: "journal_lines",
                column: "vendor_id");

            migrationBuilder.CreateIndex(
                name: "ix_journal_lines_voucher",
                table: "journal_lines",
                column: "journal_voucher_id");

            migrationBuilder.CreateIndex(
                name: "ix_journal_vouchers_org_date",
                table: "journal_vouchers",
                columns: new[] { "organization_id", "date" });

            migrationBuilder.CreateIndex(
                name: "ux_journal_vouchers_org_number",
                table: "journal_vouchers",
                columns: new[] { "organization_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_ledger_accounts_org_name",
                table: "ledger_accounts",
                columns: new[] { "organization_id", "name" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "journal_lines");

            migrationBuilder.DropTable(
                name: "journal_vouchers");

            migrationBuilder.DropTable(
                name: "ledger_accounts");

            migrationBuilder.UpdateData(
                table: "pages",
                keyColumn: "id",
                keyValue: 37,
                column: "is_implemented",
                value: false);
        }
    }
}
