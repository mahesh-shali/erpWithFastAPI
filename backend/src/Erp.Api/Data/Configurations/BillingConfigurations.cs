using Erp.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Erp.Api.Data.Configurations;

public sealed class PlanPaymentConfiguration : IEntityTypeConfiguration<PlanPayment>
{
    public void Configure(EntityTypeBuilder<PlanPayment> e)
    {
        e.ToTable("plan_payments", t =>
        {
            t.HasCheckConstraint("ck_plan_payments_plan",
                "(plan = 'Pro' AND bundle IN ('gst-documents', 'gst-filing')) OR (plan = 'ProMax' AND bundle IS NULL)");
            t.HasCheckConstraint("ck_plan_payments_status", "status IN ('Created', 'Paid', 'Expired')");
            t.HasCheckConstraint("ck_plan_payments_paid",
                "status <> 'Paid' OR (paid_at IS NOT NULL AND period_start IS NOT NULL AND period_end > period_start)");
            t.HasCheckConstraint("ck_plan_payments_total", "total > 0 AND total = amount + tax_amount AND period_days > 0");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Plan).HasMaxLength(10);
        e.Property(x => x.Bundle).HasMaxLength(20);
        e.Property(x => x.Amount).HasPrecision(12, 2);
        e.Property(x => x.TaxAmount).HasPrecision(12, 2);
        e.Property(x => x.Total).HasPrecision(12, 2);
        e.Property(x => x.Status).HasMaxLength(10);
        e.Property(x => x.Provider).HasMaxLength(20);
        e.Property(x => x.ProviderLinkId).HasMaxLength(60);
        e.Property(x => x.PaymentUrl).HasMaxLength(500);
        e.Property(x => x.ProviderPaymentId).HasMaxLength(60);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.CreatedAt }).HasDatabaseName("ix_plan_payments_org_created");
        e.HasIndex(x => x.ProviderLinkId).IsUnique().HasDatabaseName("ux_plan_payments_link");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class GspConnectionConfiguration : IEntityTypeConfiguration<GspConnection>
{
    public void Configure(EntityTypeBuilder<GspConnection> e)
    {
        e.ToTable("gsp_connections");
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.TokenEncrypted).HasMaxLength(4000);
        e.HasIndex(x => x.OrganizationId).IsUnique().HasDatabaseName("ux_gsp_connections_org");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class GstDocumentConfiguration : IEntityTypeConfiguration<GstDocument>
{
    public void Configure(EntityTypeBuilder<GstDocument> e)
    {
        e.ToTable("gst_documents", t =>
        {
            t.HasCheckConstraint("ck_gst_documents_kind", "kind IN ('E-Invoice', 'E-Way Bill')");
            t.HasCheckConstraint("ck_gst_documents_status", "status IN ('Pending', 'Generated', 'Failed', 'Cancelled')");
            t.HasCheckConstraint("ck_gst_documents_number", "status NOT IN ('Generated', 'Cancelled') OR number IS NOT NULL");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Kind).HasMaxLength(20);
        e.Property(x => x.Status).HasMaxLength(20);
        e.Property(x => x.Number).HasMaxLength(64);
        e.Property(x => x.AckNo).HasMaxLength(30);
        e.Property(x => x.SignedQr).HasMaxLength(4000);
        e.Property(x => x.Transport).HasMaxLength(300);
        e.Property(x => x.Error).HasMaxLength(1000);
        e.Property(x => x.CancelReason).HasMaxLength(100);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.SalesInvoiceId, x.Kind }).IsUnique().HasFilter("status IN ('Pending', 'Generated')")
            .HasDatabaseName("ux_gst_documents_live");
        e.HasIndex(x => x.OrganizationId).HasDatabaseName("ix_gst_documents_org");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<SalesInvoice>().WithMany().HasForeignKey(x => x.SalesInvoiceId).OnDelete(DeleteBehavior.Restrict);
    }
}
