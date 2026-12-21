using Erp.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using static Erp.Api.Data.Configurations.StockEntryConfiguration;

namespace Erp.Api.Data.Configurations;

public sealed class LabourWorkOrderConfiguration : IEntityTypeConfiguration<LabourWorkOrder>
{
    public void Configure(EntityTypeBuilder<LabourWorkOrder> e)
    {
        e.ToTable("labour_work_orders", t => t.HasCheckConstraint("ck_labour_work_orders_status", In("status", LabourStatus.All)));
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Number).HasMaxLength(30);
        e.Property(x => x.CustomerDcNo).HasMaxLength(50);
        e.Property(x => x.CustomerPoRef).HasMaxLength(50);
        e.Property(x => x.Remarks).HasMaxLength(500);
        e.Property(x => x.Status).HasMaxLength(20);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.Number }).IsUnique().HasDatabaseName("ux_labour_work_orders_org_number");
        e.HasIndex(x => new { x.OrganizationId, x.CreatedAt }).IsDescending(false, true).HasDatabaseName("ix_labour_work_orders_org_created");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Store).WithMany().HasForeignKey(x => x.StoreId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.LabourWorkOrderId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class LabourWorkOrderLineConfiguration : IEntityTypeConfiguration<LabourWorkOrderLine>
{
    public void Configure(EntityTypeBuilder<LabourWorkOrderLine> e)
    {
        e.ToTable("labour_work_order_lines", t =>
        {
            t.HasCheckConstraint("ck_labour_work_order_lines_qty", "quantity > 0 AND returned_qty >= 0 AND returned_qty <= quantity");
            t.HasCheckConstraint("ck_labour_work_order_lines_rates", "rate >= 0 AND tax_rate >= 0 AND tax_rate <= 100");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Process).HasMaxLength(200);
        e.Property(x => x.SacCode).HasMaxLength(20);
        e.Property(x => x.Rate).HasPrecision(14, 2);
        e.Property(x => x.TaxRate).HasPrecision(5, 2);
        e.HasIndex(x => x.LabourWorkOrderId).HasDatabaseName("ix_labour_work_order_lines_order");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class LabourChallanConfiguration : IEntityTypeConfiguration<LabourChallan>
{
    public void Configure(EntityTypeBuilder<LabourChallan> e)
    {
        e.ToTable("labour_challans", t => t.HasCheckConstraint("ck_labour_challans_status", In("status", DocStatus.All)));
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Number).HasMaxLength(30);
        e.Property(x => x.VehicleNo).HasMaxLength(30);
        e.Property(x => x.Remarks).HasMaxLength(500);
        e.Property(x => x.Status).HasMaxLength(20);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.Number }).IsUnique().HasDatabaseName("ux_labour_challans_org_number");
        e.HasIndex(x => new { x.OrganizationId, x.CreatedAt }).IsDescending(false, true).HasDatabaseName("ix_labour_challans_org_created");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.LabourWorkOrder).WithMany().HasForeignKey(x => x.LabourWorkOrderId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.LabourChallanId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class LabourChallanLineConfiguration : IEntityTypeConfiguration<LabourChallanLine>
{
    public void Configure(EntityTypeBuilder<LabourChallanLine> e)
    {
        e.ToTable("labour_challan_lines", t =>
            t.HasCheckConstraint("ck_labour_challan_lines_qty", "quantity > 0 AND invoiced_qty >= 0 AND invoiced_qty <= quantity"));
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.HasIndex(x => x.LabourChallanId).HasDatabaseName("ix_labour_challan_lines_challan");
        e.HasIndex(x => x.LabourWorkOrderLineId).HasDatabaseName("ix_labour_challan_lines_order_line");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<LabourWorkOrderLine>().WithMany().HasForeignKey(x => x.LabourWorkOrderLineId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class LabourInvoiceConfiguration : IEntityTypeConfiguration<LabourInvoice>
{
    public void Configure(EntityTypeBuilder<LabourInvoice> e)
    {
        e.ToTable("labour_invoices", t => t.HasCheckConstraint("ck_labour_invoices_status", In("status", DocStatus.All)));
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Number).HasMaxLength(30);
        e.Property(x => x.BillingName).HasMaxLength(200);
        e.Property(x => x.BillingAddress).HasMaxLength(800);
        e.Property(x => x.BillingTaxId).HasMaxLength(20);
        e.Property(x => x.BillingState).HasMaxLength(100);
        e.Property(x => x.BillingCountry).HasMaxLength(100);
        e.Property(x => x.Remarks).HasMaxLength(500);
        e.Property(x => x.Status).HasMaxLength(20);
        foreach (var p in new[] { nameof(LabourInvoice.SubTotal), nameof(LabourInvoice.TaxTotal), nameof(LabourInvoice.RoundOff), nameof(LabourInvoice.GrandTotal) })
            e.Property(p).HasPrecision(16, 2);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.Number }).IsUnique().HasDatabaseName("ux_labour_invoices_org_number");
        e.HasIndex(x => new { x.OrganizationId, x.CreatedAt }).IsDescending(false, true).HasDatabaseName("ix_labour_invoices_org_created");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.LabourChallan).WithMany().HasForeignKey(x => x.LabourChallanId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.LabourInvoiceId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class LabourInvoiceLineConfiguration : IEntityTypeConfiguration<LabourInvoiceLine>
{
    public void Configure(EntityTypeBuilder<LabourInvoiceLine> e)
    {
        e.ToTable("labour_invoice_lines", t =>
        {
            t.HasCheckConstraint("ck_labour_invoice_lines_quantity", "quantity > 0");
            t.HasCheckConstraint("ck_labour_invoice_lines_rates", "rate >= 0 AND tax_rate >= 0 AND tax_rate <= 100");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Process).HasMaxLength(200);
        e.Property(x => x.SacCode).HasMaxLength(20);
        e.Property(x => x.Rate).HasPrecision(14, 2);
        e.Property(x => x.TaxRate).HasPrecision(5, 2);
        e.Property(x => x.Amount).HasPrecision(16, 2);
        e.Property(x => x.TaxAmount).HasPrecision(16, 2);
        e.Property(x => x.Total).HasPrecision(16, 2);
        e.HasIndex(x => x.LabourInvoiceId).HasDatabaseName("ix_labour_invoice_lines_invoice");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<LabourChallanLine>().WithMany().HasForeignKey(x => x.LabourChallanLineId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}
