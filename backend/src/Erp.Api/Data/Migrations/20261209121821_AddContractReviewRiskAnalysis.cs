using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddContractReviewRiskAnalysis : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "contract_review",
                table: "customer_pos",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "contract_review_at",
                table: "customer_pos",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "contract_review_by_user_id",
                table: "customer_pos",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "contract_review_remarks",
                table: "customer_pos",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "risk_at",
                table: "customer_pos",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "risk_by_user_id",
                table: "customer_pos",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "risk_level",
                table: "customer_pos",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "risk_remarks",
                table: "customer_pos",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_customer_pos_contract_review",
                table: "customer_pos",
                sql: "contract_review IN ('Accepted','Accepted with Deviations','Not Accepted')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_customer_pos_risk_level",
                table: "customer_pos",
                sql: "risk_level IN ('Low','Medium','High')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_customer_pos_contract_review",
                table: "customer_pos");

            migrationBuilder.DropCheckConstraint(
                name: "ck_customer_pos_risk_level",
                table: "customer_pos");

            migrationBuilder.DropColumn(
                name: "contract_review",
                table: "customer_pos");

            migrationBuilder.DropColumn(
                name: "contract_review_at",
                table: "customer_pos");

            migrationBuilder.DropColumn(
                name: "contract_review_by_user_id",
                table: "customer_pos");

            migrationBuilder.DropColumn(
                name: "contract_review_remarks",
                table: "customer_pos");

            migrationBuilder.DropColumn(
                name: "risk_at",
                table: "customer_pos");

            migrationBuilder.DropColumn(
                name: "risk_by_user_id",
                table: "customer_pos");

            migrationBuilder.DropColumn(
                name: "risk_level",
                table: "customer_pos");

            migrationBuilder.DropColumn(
                name: "risk_remarks",
                table: "customer_pos");
        }
    }
}
