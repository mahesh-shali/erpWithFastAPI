using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Erp.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddLeadsEnquiriesChecklists : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "enquiry_id",
                table: "sales_quotations",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "checklist_questions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    question = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_checklist_questions", x => x.id);
                    table.CheckConstraint("ck_checklist_questions_kind", "kind IN ('Feasibility','Contract Review','Risk Analysis')");
                    table.ForeignKey(
                        name: "fk_checklist_questions_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "leads",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    company_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    contact_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    phone = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                    city = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    state = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    source = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    requirement = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    next_follow_up = table.Column<DateOnly>(type: "date", nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    lost_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    closed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_leads", x => x.id);
                    table.CheckConstraint("ck_leads_status", "status IN ('New','Contacted','Qualified','Converted','Lost')");
                    table.ForeignKey(
                        name: "fk_leads_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_leads_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "checklist_answers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    question_id = table.Column<Guid>(type: "uuid", nullable: true),
                    question = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    answer = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    remarks = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_checklist_answers", x => x.id);
                    table.CheckConstraint("ck_checklist_answers_answer", "answer IN ('Yes','No','N/A')");
                    table.CheckConstraint("ck_checklist_answers_kind", "kind IN ('Feasibility','Contract Review','Risk Analysis')");
                    table.ForeignKey(
                        name: "fk_checklist_answers_checklist_questions_question_id",
                        column: x => x.question_id,
                        principalTable: "checklist_questions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_checklist_answers_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "customer_enquiries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lead_id = table.Column<Guid>(type: "uuid", nullable: true),
                    enquiry_date = table.Column<DateOnly>(type: "date", nullable: false),
                    customer_ref = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    required_by = table.Column<DateOnly>(type: "date", nullable: true),
                    remarks = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    regret_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    feasibility = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    feasibility_remarks = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    feasibility_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    feasibility_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    closed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customer_enquiries", x => x.id);
                    table.CheckConstraint("ck_customer_enquiries_feasibility", "feasibility IN ('Pending','Feasible','Not Feasible')");
                    table.CheckConstraint("ck_customer_enquiries_status", "status IN ('Open','Quoted','Regretted')");
                    table.ForeignKey(
                        name: "fk_customer_enquiries_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_customer_enquiries_leads_lead_id",
                        column: x => x.lead_id,
                        principalTable: "leads",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_customer_enquiries_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "customer_enquiry_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_enquiry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: true),
                    description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    target_rate = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customer_enquiry_lines", x => x.id);
                    table.CheckConstraint("ck_customer_enquiry_lines_item", "product_id IS NOT NULL OR description IS NOT NULL");
                    table.CheckConstraint("ck_customer_enquiry_lines_quantity", "quantity > 0");
                    table.CheckConstraint("ck_customer_enquiry_lines_rate", "target_rate IS NULL OR target_rate >= 0");
                    table.ForeignKey(
                        name: "fk_customer_enquiry_lines_customer_enquiries_customer_enquiry_",
                        column: x => x.customer_enquiry_id,
                        principalTable: "customer_enquiries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_customer_enquiry_lines_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_customer_enquiry_lines_products_product_id",
                        column: x => x.product_id,
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "menu_groups",
                columns: new[] { "id", "key", "module_id", "name", "sort_order" },
                values: new object[] { 107, "master-general", 1, "General", 47 });

            migrationBuilder.InsertData(
                table: "pages",
                columns: new[] { "id", "group_id", "is_active", "is_implemented", "key", "name", "route", "sort_order" },
                values: new object[,]
                {
                    { 58, 301, true, true, "leads", "Leads", "/sales/leads", 1 },
                    { 59, 301, true, true, "enquiries", "Customer Enquiries", "/sales/enquiries", 2 },
                    { 60, 107, true, true, "checklists", "Checklists", "/master/checklists", 10 }
                });

            migrationBuilder.InsertData(
                table: "role_page_permissions",
                columns: new[] { "id", "can_delete", "can_read", "can_update", "can_write", "is_restricted", "is_visible", "organization_id", "page_id", "role_id", "updated_at", "updated_by_user_id" },
                values: new object[,]
                {
                    { 158, true, true, true, true, false, true, null, 58, 1, null, null },
                    { 159, true, true, true, true, false, true, null, 59, 1, null, null },
                    { 258, false, true, true, true, false, true, null, 58, 2, null, null },
                    { 259, false, true, true, true, false, true, null, 59, 2, null, null },
                    { 458, false, true, true, true, false, true, null, 58, 4, null, null },
                    { 459, false, true, true, true, false, true, null, 59, 4, null, null },
                    { 160, true, true, true, true, false, true, null, 60, 1, null, null },
                    { 260, false, true, false, false, false, true, null, 60, 2, null, null },
                    { 460, false, true, true, true, false, true, null, 60, 4, null, null }
                });

            migrationBuilder.CreateIndex(
                name: "ix_sales_quotations_enquiry",
                table: "sales_quotations",
                column: "enquiry_id");

            migrationBuilder.CreateIndex(
                name: "ix_checklist_answers_org_document",
                table: "checklist_answers",
                columns: new[] { "organization_id", "kind", "document_id" });

            migrationBuilder.CreateIndex(
                name: "ix_checklist_answers_question_id",
                table: "checklist_answers",
                column: "question_id");

            migrationBuilder.CreateIndex(
                name: "ix_checklist_questions_org_kind",
                table: "checklist_questions",
                columns: new[] { "organization_id", "kind", "sort_order" });

            migrationBuilder.CreateIndex(
                name: "ix_customer_enquiries_customer_id",
                table: "customer_enquiries",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_customer_enquiries_lead",
                table: "customer_enquiries",
                column: "lead_id");

            migrationBuilder.CreateIndex(
                name: "ix_customer_enquiries_org_created",
                table: "customer_enquiries",
                columns: new[] { "organization_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_customer_enquiries_org_customer",
                table: "customer_enquiries",
                columns: new[] { "organization_id", "customer_id" });

            migrationBuilder.CreateIndex(
                name: "ux_customer_enquiries_org_number",
                table: "customer_enquiries",
                columns: new[] { "organization_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_customer_enquiry_lines_enquiry",
                table: "customer_enquiry_lines",
                column: "customer_enquiry_id");

            migrationBuilder.CreateIndex(
                name: "ix_customer_enquiry_lines_organization_id",
                table: "customer_enquiry_lines",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_customer_enquiry_lines_product_id",
                table: "customer_enquiry_lines",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "ix_leads_customer",
                table: "leads",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_leads_org_created",
                table: "leads",
                columns: new[] { "organization_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ux_leads_org_number",
                table: "leads",
                columns: new[] { "organization_id", "number" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_sales_quotations_customer_enquiries_enquiry_id",
                table: "sales_quotations",
                column: "enquiry_id",
                principalTable: "customer_enquiries",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_sales_quotations_customer_enquiries_enquiry_id",
                table: "sales_quotations");

            migrationBuilder.DropTable(
                name: "checklist_answers");

            migrationBuilder.DropTable(
                name: "customer_enquiry_lines");

            migrationBuilder.DropTable(
                name: "checklist_questions");

            migrationBuilder.DropTable(
                name: "customer_enquiries");

            migrationBuilder.DropTable(
                name: "leads");

            migrationBuilder.DropIndex(
                name: "ix_sales_quotations_enquiry",
                table: "sales_quotations");

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 158);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 159);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 160);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 258);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 259);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 260);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 458);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 459);

            migrationBuilder.DeleteData(
                table: "role_page_permissions",
                keyColumn: "id",
                keyValue: 460);

            migrationBuilder.DeleteData(
                table: "pages",
                keyColumn: "id",
                keyValue: 58);

            migrationBuilder.DeleteData(
                table: "pages",
                keyColumn: "id",
                keyValue: 59);

            migrationBuilder.DeleteData(
                table: "pages",
                keyColumn: "id",
                keyValue: 60);

            migrationBuilder.DeleteData(
                table: "menu_groups",
                keyColumn: "id",
                keyValue: 107);

            migrationBuilder.DropColumn(
                name: "enquiry_id",
                table: "sales_quotations");
        }
    }
}
