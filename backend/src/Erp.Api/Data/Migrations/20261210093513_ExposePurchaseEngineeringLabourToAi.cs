using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Api.Data.Migrations
{
    /// <summary>
    /// Lets the AI assistant (read-only role erp_ai_ro) answer questions about purchasing (vendors, purchase orders, goods
    /// received), engineering (materials, processes, bills of materials) and labour work (job-work orders, challans,
    /// invoices): tenant RLS + SELECT, like ExposeSalesFlowToAi. Which of these tables a user's question may touch still
    /// depends on their page rights (PAGE_TABLES in ai-service/app/sql_guard.py).
    /// Vendors are granted column by column: bank name, account number, IFSC and PAN stay unreadable to the AI.
    /// </summary>
    public partial class ExposePurchaseEngineeringLabourToAi : Migration
    {
        private static readonly string[] Tables =
        [
            "vendors", "purchase_orders", "purchase_order_lines", "goods_receipts", "goods_receipt_lines",
            "materials", "processes", "boms", "bom_lines", "bom_operations",
            "labour_work_orders", "labour_work_order_lines", "labour_challans", "labour_challan_lines",
            "labour_invoices", "labour_invoice_lines",
        ];

        private const string VendorColumns =
            "id, organization_id, name, contact_person, email, phone, tax_id, address, city, state, postal_code, country, " +
            "payment_terms_days, notes, created_at";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var t in Tables)
            {
                migrationBuilder.Sql($"ALTER TABLE {t} ENABLE ROW LEVEL SECURITY;");
                migrationBuilder.Sql($"DROP POLICY IF EXISTS tenant_isolation ON {t};");
                migrationBuilder.Sql(
                    $"CREATE POLICY tenant_isolation ON {t} " +
                    "USING (organization_id = NULLIF(current_setting('app.org_id', true), '')::uuid);");
            }
            migrationBuilder.Sql($"GRANT SELECT ({VendorColumns}) ON vendors TO erp_ai_ro;");
            migrationBuilder.Sql($"GRANT SELECT ON {string.Join(", ", Tables.Skip(1))} TO erp_ai_ro;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"REVOKE SELECT ON {string.Join(", ", Tables.Skip(1))} FROM erp_ai_ro;");
            migrationBuilder.Sql($"REVOKE SELECT ({VendorColumns}) ON vendors FROM erp_ai_ro;");
            foreach (var t in Tables)
            {
                migrationBuilder.Sql($"DROP POLICY IF EXISTS tenant_isolation ON {t};");
                migrationBuilder.Sql($"ALTER TABLE {t} DISABLE ROW LEVEL SECURITY;");
            }
        }
    }
}
