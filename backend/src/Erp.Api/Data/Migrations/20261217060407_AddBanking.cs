using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Erp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddBanking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "bank_accounts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    account_type = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    bank_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    account_no = table.Column<string>(type: "character varying(34)", maxLength: 34, nullable: true),
                    ifsc = table.Column<string>(type: "character varying(11)", maxLength: 11, nullable: true),
                    opening_balance = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    opening_date = table.Column<DateOnly>(type: "date", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bank_accounts", x => x.id);
                    table.CheckConstraint("ck_bank_accounts_type", "account_type IN ('Bank','Cash')");
                    table.ForeignKey(
                        name: "fk_bank_accounts_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "expense_bills",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    vendor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    head = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    bill_date = table.Column<DateOnly>(type: "date", nullable: false),
                    vendor_bill_no = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    vendor_bill_date = table.Column<DateOnly>(type: "date", nullable: false),
                    due_date = table.Column<DateOnly>(type: "date", nullable: false),
                    remarks = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    sub_total = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    tax_total = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    round_off = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    grand_total = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    cancelled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_expense_bills", x => x.id);
                    table.CheckConstraint("ck_expense_bills_status", "status IN ('Submitted','Cancelled')");
                    table.ForeignKey(
                        name: "fk_expense_bills_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_expense_bills_vendors_vendor_id",
                        column: x => x.vendor_id,
                        principalTable: "vendors",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "bank_transactions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    bank_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    to_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    vendor_id = table.Column<Guid>(type: "uuid", nullable: true),
                    head = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    party_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    reference = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    amount = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    remarks = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    cleared_on = table.Column<DateOnly>(type: "date", nullable: true),
                    to_cleared_on = table.Column<DateOnly>(type: "date", nullable: true),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    cancelled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bank_transactions", x => x.id);
                    table.CheckConstraint("ck_bank_transactions_amount", "amount > 0");
                    table.CheckConstraint("ck_bank_transactions_kind", "kind IN ('Receipt','Payment','Transfer')");
                    table.CheckConstraint("ck_bank_transactions_mode", "mode IN ('NEFT','RTGS','IMPS','UPI','Cheque','Card','Cash','Auto debit')");
                    table.CheckConstraint("ck_bank_transactions_party", "CASE kind WHEN 'Transfer' THEN to_account_id IS NOT NULL AND to_account_id <> bank_account_id AND num_nonnulls(customer_id, vendor_id, head) = 0 WHEN 'Receipt' THEN to_account_id IS NULL AND vendor_id IS NULL AND num_nonnulls(customer_id, head) = 1 ELSE to_account_id IS NULL AND customer_id IS NULL AND num_nonnulls(vendor_id, head) = 1 END");
                    table.CheckConstraint("ck_bank_transactions_status", "status IN ('Submitted','Cancelled')");
                    table.ForeignKey(
                        name: "fk_bank_transactions_bank_accounts_bank_account_id",
                        column: x => x.bank_account_id,
                        principalTable: "bank_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_bank_transactions_bank_accounts_to_account_id",
                        column: x => x.to_account_id,
                        principalTable: "bank_accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_bank_transactions_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_bank_transactions_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_bank_transactions_vendors_vendor_id",
                        column: x => x.vendor_id,
                        principalTable: "vendors",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "expense_bill_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    expense_bill_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    sac_code = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    amount = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    tax_rate = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    tax_amount = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_expense_bill_lines", x => x.id);
                    table.CheckConstraint("ck_expense_bill_lines_amount", "amount > 0 AND tax_rate >= 0");
                    table.ForeignKey(
                        name: "fk_expense_bill_lines_expense_bills_expense_bill_id",
                        column: x => x.expense_bill_id,
                        principalTable: "expense_bills",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_expense_bill_lines_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "bank_allocations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bank_transaction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sales_invoice_id = table.Column<Guid>(type: "uuid", nullable: true),
                    labour_invoice_id = table.Column<Guid>(type: "uuid", nullable: true),
                    purchase_bill_id = table.Column<Guid>(type: "uuid", nullable: true),
                    expense_bill_id = table.Column<Guid>(type: "uuid", nullable: true),
                    amount = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false),
                    deduction = table.Column<decimal>(type: "numeric(16,2)", precision: 16, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bank_allocations", x => x.id);
                    table.CheckConstraint("ck_bank_allocations_amount", "amount >= 0 AND deduction >= 0 AND amount + deduction > 0");
                    table.CheckConstraint("ck_bank_allocations_document", "num_nonnulls(sales_invoice_id, labour_invoice_id, purchase_bill_id, expense_bill_id) = 1");
                    table.ForeignKey(
                        name: "fk_bank_allocations_bank_transactions_bank_transaction_id",
                        column: x => x.bank_transaction_id,
                        principalTable: "bank_transactions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_bank_allocations_expense_bills_expense_bill_id",
                        column: x => x.expense_bill_id,
                        principalTable: "expense_bills",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_bank_allocations_labour_invoices_labour_invoice_id",
                        column: x => x.labour_invoice_id,
                        principalTable: "labour_invoices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_bank_allocations_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_bank_allocations_purchase_bills_purchase_bill_id",
                        column: x => x.purchase_bill_id,
                        principalTable: "purchase_bills",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_bank_allocations_sales_invoices_sales_invoice_id",
                        column: x => x.sales_invoice_id,
                        principalTable: "sales_invoices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "menu_groups",
                columns: new[] { "id", "key", "module_id", "name", "sort_order" },
                values: new object[] { 605, "accounts-banking", 6, "Banking", 5 });

            migrationBuilder.UpdateData(
                table: "pages",
                keyColumn: "id",
                keyValue: 18,
                column: "is_implemented",
                value: true);

            migrationBuilder.UpdateData(
                table: "pages",
                keyColumn: "id",
                keyValue: 19,
                column: "is_implemented",
                value: true);

            migrationBuilder.InsertData(
                table: "pages",
                columns: new[] { "id", "group_id", "is_active", "is_implemented", "key", "name", "route", "sort_order" },
                values: new object[,]
                {
                    { 76, 602, true, true, "expense-bills", "Expense Bills", "/accounts/expense-bills", 5 },
                    { 74, 605, true, true, "bank-accounts", "Bank Accounts", "/accounts/bank-accounts", 10 },
                    { 75, 605, true, true, "bank-transactions", "Bank Transactions", "/accounts/bank-transactions", 20 }
                });

            migrationBuilder.InsertData(
                table: "role_page_permissions",
                columns: new[] { "id", "can_delete", "can_read", "can_update", "can_write", "is_restricted", "is_visible", "organization_id", "page_id", "role_id", "updated_at", "updated_by_user_id" },
                values: new object[,]
                {
                    { 176, true, true, true, true, false, true, null, 76, 1, null, null },
                    { 276, false, false, false, false, false, false, null, 76, 2, null, null },
                    { 476, false, true, true, true, false, true, null, 76, 4, null, null },
                    { 174, true, true, true, true, false, true, null, 74, 1, null, null },
                    { 175, true, true, true, true, false, true, null, 75, 1, null, null },
                    { 274, false, false, false, false, false, false, null, 74, 2, null, null },
                    { 275, false, false, false, false, false, false, null, 75, 2, null, null },
                    { 474, false, true, false, false, false, true, null, 74, 4, null, null },
                    { 475, false, true, true, true, false, true, null, 75, 4, null, null }
                });

            migrationBuilder.CreateIndex(
                name: "ux_bank_accounts_org_name",
                table: "bank_accounts",
                columns: new[] { "organization_id", "name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bank_allocations_expense_bill_id",
                table: "bank_allocations",
                column: "expense_bill_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_allocations_labour_invoice_id",
                table: "bank_allocations",
                column: "labour_invoice_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_allocations_organization_id",
                table: "bank_allocations",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_allocations_purchase_bill_id",
                table: "bank_allocations",
                column: "purchase_bill_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_allocations_sales_invoice_id",
                table: "bank_allocations",
                column: "sales_invoice_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_allocations_transaction",
                table: "bank_allocations",
                column: "bank_transaction_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_transactions_account_date",
                table: "bank_transactions",
                columns: new[] { "bank_account_id", "date" });

            migrationBuilder.CreateIndex(
                name: "ix_bank_transactions_customer_id",
                table: "bank_transactions",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_bank_transactions_org_kind_created",
                table: "bank_transactions",
                columns: new[] { "organization_id", "kind", "created_at" },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "ix_bank_transactions_to_account_date",
                table: "bank_transactions",
                columns: new[] { "to_account_id", "date" });

            migrationBuilder.CreateIndex(
                name: "ix_bank_transactions_vendor_id",
                table: "bank_transactions",
                column: "vendor_id");

            migrationBuilder.CreateIndex(
                name: "ux_bank_transactions_org_number",
                table: "bank_transactions",
                columns: new[] { "organization_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_expense_bill_lines_bill",
                table: "expense_bill_lines",
                column: "expense_bill_id");

            migrationBuilder.CreateIndex(
                name: "ix_expense_bill_lines_organization_id",
                table: "expense_bill_lines",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_expense_bills_org_created",
                table: "expense_bills",
                columns: new[] { "organization_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ux_expense_bills_org_number",
                table: "expense_bills",
                columns: new[] { "organization_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_expense_bills_vendor_bill",
                table: "expense_bills",
                columns: new[] { "vendor_id", "vendor_bill_no" },
                unique: true,
                filter: "status <> 'Cancelled'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bank_allocations");

            migrationBuilder.DropTable(
                name: "expense_bill_lines");

            migrationBuilder.DropTable(
                name: "bank_transactions");

            migrationBuilder.DropTable(
                name: "expense_bills");

            migrationBuilder.DropTable(
                name: "bank_accounts");

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 174);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 175);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 176);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 274);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 275);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 276);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 474);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 475);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 476);

            migrationBuilder.DeleteData(
                table: "pages",
                keyColumn: "id",
                keyValue: 74);

            migrationBuilder.DeleteData(
                table: "pages",
                keyColumn: "id",
                keyValue: 75);

            migrationBuilder.DeleteData(
                table: "pages",
                keyColumn: "id",
                keyValue: 76);

            migrationBuilder.DeleteData(
                table: "menu_groups",
                keyColumn: "id",
                keyValue: 605);

            migrationBuilder.UpdateData(
                table: "pages",
                keyColumn: "id",
                keyValue: 18,
                column: "is_implemented",
                value: false);

            migrationBuilder.UpdateData(
                table: "pages",
                keyColumn: "id",
                keyValue: 19,
                column: "is_implemented",
                value: false);
        }
    }
}
