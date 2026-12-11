using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomerPoApproval : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "approval_remarks",
                table: "customer_pos",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "approval_status",
                table: "customer_pos",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Pending");

            migrationBuilder.AddColumn<DateTime>(
                name: "approved_at",
                table: "customer_pos",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "approved_by_user_id",
                table: "customer_pos",
                type: "uuid",
                nullable: true);

            // P.O.s confirmed before approvals existed count as authorized (by nobody in particular, when confirmed);
            // drafts wait for approval.
            migrationBuilder.Sql("""
                UPDATE customer_pos SET approval_status = 'Authorized', approved_at = confirmed_at
                WHERE status <> 'Draft';
                """);

            migrationBuilder.CreateIndex(
                name: "ix_customer_pos_org_approval",
                table: "customer_pos",
                columns: new[] { "organization_id", "approval_status" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_customer_pos_approval",
                table: "customer_pos",
                sql: "approval_status IN ('Pending','Authorized','Rejected')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_customer_pos_org_approval",
                table: "customer_pos");

            migrationBuilder.DropCheckConstraint(
                name: "ck_customer_pos_approval",
                table: "customer_pos");

            migrationBuilder.DropColumn(
                name: "approval_remarks",
                table: "customer_pos");

            migrationBuilder.DropColumn(
                name: "approval_status",
                table: "customer_pos");

            migrationBuilder.DropColumn(
                name: "approved_at",
                table: "customer_pos");

            migrationBuilder.DropColumn(
                name: "approved_by_user_id",
                table: "customer_pos");
        }
    }
}
