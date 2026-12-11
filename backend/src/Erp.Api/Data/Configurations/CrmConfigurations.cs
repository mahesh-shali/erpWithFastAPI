using Erp.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using static Erp.Api.Data.Configurations.StockEntryConfiguration;

namespace Erp.Api.Data.Configurations;

public sealed class LeadConfiguration : IEntityTypeConfiguration<Lead>
{
    public void Configure(EntityTypeBuilder<Lead> e)
    {
        e.ToTable("leads", t => t.HasCheckConstraint("ck_leads_status", In("status", LeadStatus.All)));
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Number).HasMaxLength(30);
        e.Property(x => x.CompanyName).HasMaxLength(200);
        e.Property(x => x.ContactName).HasMaxLength(100);
        e.Property(x => x.Phone).HasMaxLength(30);
        e.Property(x => x.Email).HasMaxLength(320);
        e.Property(x => x.City).HasMaxLength(100);
        e.Property(x => x.State).HasMaxLength(100);
        e.Property(x => x.Source).HasMaxLength(50);
        e.Property(x => x.Requirement).HasMaxLength(1000);
        e.Property(x => x.Status).HasMaxLength(20);
        e.Property(x => x.LostReason).HasMaxLength(500);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.Number }).IsUnique().HasDatabaseName("ux_leads_org_number");
        e.HasIndex(x => new { x.OrganizationId, x.CreatedAt }).IsDescending(false, true).HasDatabaseName("ix_leads_org_created");
        e.HasIndex(x => x.CustomerId).HasDatabaseName("ix_leads_customer");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class CustomerEnquiryConfiguration : IEntityTypeConfiguration<CustomerEnquiry>
{
    public void Configure(EntityTypeBuilder<CustomerEnquiry> e)
    {
        e.ToTable("customer_enquiries", t =>
        {
            t.HasCheckConstraint("ck_customer_enquiries_status", In("status", EnquiryStatus.All));
            t.HasCheckConstraint("ck_customer_enquiries_feasibility", In("feasibility", FeasibilityResult.All));
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Number).HasMaxLength(30);
        e.Property(x => x.CustomerRef).HasMaxLength(50);
        e.Property(x => x.Remarks).HasMaxLength(500);
        e.Property(x => x.Status).HasMaxLength(20);
        e.Property(x => x.RegretReason).HasMaxLength(500);
        e.Property(x => x.Feasibility).HasMaxLength(20);
        e.Property(x => x.FeasibilityRemarks).HasMaxLength(1000);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.Number }).IsUnique().HasDatabaseName("ux_customer_enquiries_org_number");
        e.HasIndex(x => new { x.OrganizationId, x.CreatedAt }).IsDescending(false, true).HasDatabaseName("ix_customer_enquiries_org_created");
        e.HasIndex(x => new { x.OrganizationId, x.CustomerId }).HasDatabaseName("ix_customer_enquiries_org_customer");
        e.HasIndex(x => x.LeadId).HasDatabaseName("ix_customer_enquiries_lead");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Lead).WithMany().HasForeignKey(x => x.LeadId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.CustomerEnquiryId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class CustomerEnquiryLineConfiguration : IEntityTypeConfiguration<CustomerEnquiryLine>
{
    public void Configure(EntityTypeBuilder<CustomerEnquiryLine> e)
    {
        e.ToTable("customer_enquiry_lines", t =>
        {
            t.HasCheckConstraint("ck_customer_enquiry_lines_quantity", "quantity > 0");
            t.HasCheckConstraint("ck_customer_enquiry_lines_item", "product_id IS NOT NULL OR description IS NOT NULL");
            t.HasCheckConstraint("ck_customer_enquiry_lines_rate", "target_rate IS NULL OR target_rate >= 0");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Description).HasMaxLength(300);
        e.Property(x => x.TargetRate).HasPrecision(14, 2);
        e.HasIndex(x => x.CustomerEnquiryId).HasDatabaseName("ix_customer_enquiry_lines_enquiry");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class ChecklistQuestionConfiguration : IEntityTypeConfiguration<ChecklistQuestion>
{
    public void Configure(EntityTypeBuilder<ChecklistQuestion> e)
    {
        e.ToTable("checklist_questions", t => t.HasCheckConstraint("ck_checklist_questions_kind", In("kind", ChecklistKind.All)));
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Kind).HasMaxLength(30);
        e.Property(x => x.Question).HasMaxLength(300);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.Kind, x.SortOrder }).HasDatabaseName("ix_checklist_questions_org_kind");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ChecklistAnswerConfiguration : IEntityTypeConfiguration<ChecklistAnswer>
{
    public void Configure(EntityTypeBuilder<ChecklistAnswer> e)
    {
        e.ToTable("checklist_answers", t =>
        {
            t.HasCheckConstraint("ck_checklist_answers_kind", In("kind", ChecklistKind.All));
            t.HasCheckConstraint("ck_checklist_answers_answer", In("answer", ChecklistAnswerValue.All));
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Kind).HasMaxLength(30);
        e.Property(x => x.Question).HasMaxLength(300);
        e.Property(x => x.Answer).HasMaxLength(10);
        e.Property(x => x.Remarks).HasMaxLength(300);
        e.HasIndex(x => new { x.OrganizationId, x.Kind, x.DocumentId }).HasDatabaseName("ix_checklist_answers_org_document");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<ChecklistQuestion>().WithMany().HasForeignKey(x => x.QuestionId).OnDelete(DeleteBehavior.SetNull);
    }
}
