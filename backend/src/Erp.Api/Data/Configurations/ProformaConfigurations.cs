using Erp.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using static Erp.Api.Data.Configurations.StockEntryConfiguration;

namespace Erp.Api.Data.Configurations;

public sealed class ProformaInvoiceConfiguration : IEntityTypeConfiguration<ProformaInvoice>
{
    public void Configure(EntityTypeBuilder<ProformaInvoice> e)
    {
        e.ToTable("proforma_invoices", t =>
        {
            t.HasCheckConstraint("ck_proforma_invoices_status", In("status", DocStatus.All));
            t.HasCheckConstraint("ck_proforma_invoices_advance", "advance_percent >= 0 AND advance_percent <= 100");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Number).HasMaxLength(30);
        e.Property(x => x.PaymentTerms).HasMaxLength(200);
        e.Property(x => x.Remarks).HasMaxLength(500);
        e.Property(x => x.BillingName).HasMaxLength(200);
        e.Property(x => x.BillingAddress).HasMaxLength(800);
        e.Property(x => x.BillingTaxId).HasMaxLength(20);
        e.Property(x => x.BillingState).HasMaxLength(100);
        e.Property(x => x.BillingCountry).HasMaxLength(100);
        e.Property(x => x.SubTotal).HasPrecision(16, 2);
        e.Property(x => x.TaxTotal).HasPrecision(16, 2);
        e.Property(x => x.RoundOff).HasPrecision(8, 2);
        e.Property(x => x.GrandTotal).HasPrecision(16, 2);
        e.Property(x => x.AdvancePercent).HasPrecision(5, 2);
        e.Property(x => x.AdvanceAmount).HasPrecision(16, 2);
        e.Property(x => x.Status).HasMaxLength(20);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.Number }).IsUnique().HasDatabaseName("ux_proforma_invoices_org_number");
        e.HasIndex(x => new { x.OrganizationId, x.CreatedAt }).IsDescending(false, true).HasDatabaseName("ix_proforma_invoices_org_created");
        e.HasIndex(x => x.CustomerPoId).HasDatabaseName("ix_proforma_invoices_po");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.CustomerPo).WithMany().HasForeignKey(x => x.CustomerPoId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.ProformaInvoiceId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ProformaInvoiceLineConfiguration : IEntityTypeConfiguration<ProformaInvoiceLine>
{
    public void Configure(EntityTypeBuilder<ProformaInvoiceLine> e)
    {
        e.ToTable("proforma_invoice_lines", t => t.HasCheckConstraint("ck_proforma_invoice_lines_quantity", "quantity > 0"));
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.HsnCode).HasMaxLength(20);
        e.Property(x => x.Rate).HasPrecision(14, 2);
        e.Property(x => x.TaxRate).HasPrecision(5, 2);
        e.Property(x => x.Amount).HasPrecision(16, 2);
        e.Property(x => x.TaxAmount).HasPrecision(16, 2);
        e.HasIndex(x => x.ProformaInvoiceId).HasDatabaseName("ix_proforma_invoice_lines_pi");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<CustomerPoLine>().WithMany().HasForeignKey(x => x.CustomerPoLineId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}
