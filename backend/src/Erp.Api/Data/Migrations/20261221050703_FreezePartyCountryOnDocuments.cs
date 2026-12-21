using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class FreezePartyCountryOnDocuments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "billing_country",
                table: "sales_invoices",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "vendor_country",
                table: "purchase_bills",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "vendor_state",
                table: "purchase_bills",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "billing_country",
                table: "proforma_invoices",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "billing_country",
                table: "labour_invoices",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "vendor_country",
                table: "expense_bills",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "vendor_state",
                table: "expense_bills",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "vendor_country",
                table: "debit_notes",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "vendor_state",
                table: "debit_notes",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            // Existing documents were read with the party's current details until now: freeze those, so nothing shown today changes.
            foreach (var table in new[] { "sales_invoices", "labour_invoices", "proforma_invoices" })
                migrationBuilder.Sql($"""
                    UPDATE {table} d SET billing_country = c.country
                    FROM customers c WHERE c.id = d.customer_id;
                    """);
            foreach (var table in new[] { "purchase_bills", "debit_notes", "expense_bills" })
                migrationBuilder.Sql($"""
                    UPDATE {table} d SET vendor_state = v.state, vendor_country = v.country
                    FROM vendors v WHERE v.id = d.vendor_id;
                    """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "billing_country",
                table: "sales_invoices");

            migrationBuilder.DropColumn(
                name: "vendor_country",
                table: "purchase_bills");

            migrationBuilder.DropColumn(
                name: "vendor_state",
                table: "purchase_bills");

            migrationBuilder.DropColumn(
                name: "billing_country",
                table: "proforma_invoices");

            migrationBuilder.DropColumn(
                name: "billing_country",
                table: "labour_invoices");

            migrationBuilder.DropColumn(
                name: "vendor_country",
                table: "expense_bills");

            migrationBuilder.DropColumn(
                name: "vendor_state",
                table: "expense_bills");

            migrationBuilder.DropColumn(
                name: "vendor_country",
                table: "debit_notes");

            migrationBuilder.DropColumn(
                name: "vendor_state",
                table: "debit_notes");
        }
    }
}
