using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Api.Data.Migrations
{
    /// <summary>
    /// Lets the AI assistant (read-only role erp_ai_ro) answer questions about delivery challans (goods dispatched to customers) and proforma
    /// invoices (advance bills on a customer P.O.): tenant RLS + SELECT, like ExposePurchaseEngineeringLabourToAi. Which
    /// of them a user's question may touch depends on their page rights (PAGE_TABLES in ai-service/app/sql_guard.py).
    /// </summary>
    public partial class ExposeDeliveryChallansAndProformasToAi : Migration
    {
        private static readonly string[] Tables =
            ["delivery_challans", "delivery_challan_lines", "proforma_invoices", "proforma_invoice_lines"];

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
            migrationBuilder.Sql($"GRANT SELECT ON {string.Join(", ", Tables)} TO erp_ai_ro;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"REVOKE SELECT ON {string.Join(", ", Tables)} FROM erp_ai_ro;");
            foreach (var t in Tables)
            {
                migrationBuilder.Sql($"DROP POLICY IF EXISTS tenant_isolation ON {t};");
                migrationBuilder.Sql($"ALTER TABLE {t} DISABLE ROW LEVEL SECURITY;");
            }
        }
    }
}
