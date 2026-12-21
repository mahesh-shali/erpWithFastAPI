using Erp.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using static Erp.Api.Data.Configurations.StockEntryConfiguration;

namespace Erp.Api.Data.Configurations;

public sealed class CustomerPoConfiguration : IEntityTypeConfiguration<CustomerPo>
{
    public void Configure(EntityTypeBuilder<CustomerPo> e)
    {
        e.ToTable("customer_pos", t =>
        {
            t.HasCheckConstraint("ck_customer_pos_status", In("status", CustomerPoStatus.All));
            t.HasCheckConstraint("ck_customer_pos_approval", In("approval_status", ApprovalStatus.All));
            t.HasCheckConstraint("ck_customer_pos_contract_review", In("contract_review", ContractReviewResult.All));
            t.HasCheckConstraint("ck_customer_pos_risk_level", In("risk_level", RiskLevel.All));
        });
        e.Property(x => x.ContractReview).HasMaxLength(30);
        e.Property(x => x.ContractReviewRemarks).HasMaxLength(1000);
        e.Property(x => x.RiskLevel).HasMaxLength(10);
        e.Property(x => x.RiskRemarks).HasMaxLength(1000);
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Number).HasMaxLength(20);
        e.Property(x => x.CustomerPoNo).HasMaxLength(50);
        e.Property(x => x.Status).HasMaxLength(20).HasDefaultValue(CustomerPoStatus.Draft);
        e.Property(x => x.Remarks).HasMaxLength(500);
        e.Property(x => x.ApprovalStatus).HasMaxLength(20);
        e.Property(x => x.ApprovalRemarks).HasMaxLength(500);
        e.Property(x => x.SubTotal).HasPrecision(16, 2);
        e.Property(x => x.TaxTotal).HasPrecision(16, 2);
        e.Property(x => x.GrandTotal).HasPrecision(16, 2);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);

        e.HasIndex(x => new { x.OrganizationId, x.Number }).IsUnique().HasDatabaseName("ux_customer_pos_org_number");
        e.HasIndex(x => new { x.OrganizationId, x.ApprovalStatus }).HasDatabaseName("ix_customer_pos_org_approval");
        e.HasIndex(x => new { x.OrganizationId, x.CreatedAt }).IsDescending(false, true).HasDatabaseName("ix_customer_pos_org_created");
        e.HasIndex(x => new { x.OrganizationId, x.CustomerId }).HasDatabaseName("ix_customer_pos_org_customer");

        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.CustomerPoId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Quotation).WithMany().HasForeignKey(x => x.QuotationId).OnDelete(DeleteBehavior.Restrict);
        e.HasIndex(x => x.QuotationId).HasDatabaseName("ix_customer_pos_quotation");
    }
}

public sealed class CustomerPoAmendmentConfiguration : IEntityTypeConfiguration<CustomerPoAmendment>
{
    public void Configure(EntityTypeBuilder<CustomerPoAmendment> e)
    {
        e.ToTable("customer_po_amendments", t =>
        {
            t.HasCheckConstraint("ck_customer_po_amendments_no", "amendment_no > 0");
            t.HasCheckConstraint("ck_customer_po_amendments_status", "status IN ('Pending', 'Authorized', 'Rejected')");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Reason).HasMaxLength(500);
        e.Property(x => x.Status).HasMaxLength(20);
        e.Property(x => x.Previous).HasColumnType("jsonb");
        e.Property(x => x.DecisionRemarks).HasMaxLength(500);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.CustomerPoId, x.AmendmentNo }).IsUnique().HasDatabaseName("ux_customer_po_amendments_po_no");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<CustomerPo>().WithMany().HasForeignKey(x => x.CustomerPoId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class CustomerPoLineConfiguration : IEntityTypeConfiguration<CustomerPoLine>
{
    public void Configure(EntityTypeBuilder<CustomerPoLine> e)
    {
        e.ToTable("customer_po_lines", t =>
        {
            t.HasCheckConstraint("ck_customer_po_lines_quantity", "quantity > 0");
            t.HasCheckConstraint("ck_customer_po_lines_rate", "rate >= 0 AND tax_rate >= 0 AND tax_rate <= 100");
            t.HasCheckConstraint("ck_customer_po_lines_produced", "produced_qty >= 0");
            t.HasCheckConstraint("ck_customer_po_lines_invoiced", "invoiced_qty >= 0 AND invoiced_qty <= quantity");
            t.HasCheckConstraint("ck_customer_po_lines_dispatched", "dispatched_qty >= invoiced_qty AND dispatched_qty <= quantity");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Rate).HasPrecision(14, 2);
        e.Property(x => x.TaxRate).HasPrecision(5, 2);
        e.Property(x => x.Amount).HasPrecision(16, 2);
        e.Property(x => x.TaxAmount).HasPrecision(16, 2);
        e.HasIndex(x => x.CustomerPoId).HasDatabaseName("ix_customer_po_lines_po");
        e.HasIndex(x => new { x.OrganizationId, x.ProductId }).HasDatabaseName("ix_customer_po_lines_org_prod");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class WorkOrderConfiguration : IEntityTypeConfiguration<WorkOrder>
{
    public void Configure(EntityTypeBuilder<WorkOrder> e)
    {
        e.ToTable(t =>
        {
            t.HasCheckConstraint("ck_work_orders_status", In("status", DocStatus.All));
            t.HasCheckConstraint("ck_work_orders_quantity", "quantity > 0");
            t.HasCheckConstraint("ck_work_orders_cost", "other_cost >= 0");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Number).HasMaxLength(20);
        e.Property(x => x.Status).HasMaxLength(20).HasDefaultValue(DocStatus.Draft);
        e.Property(x => x.Remarks).HasMaxLength(500);
        e.Property(x => x.OtherCost).HasPrecision(16, 2);
        e.Property(x => x.MaterialCost).HasPrecision(16, 2);
        e.Property(x => x.UnitCost).HasPrecision(14, 4);
        e.Property(x => x.TotalCost).HasPrecision(16, 2);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);

        e.HasIndex(x => new { x.OrganizationId, x.Number }).IsUnique().HasDatabaseName("ux_work_orders_org_number");
        e.HasIndex(x => new { x.OrganizationId, x.CreatedAt }).IsDescending(false, true).HasDatabaseName("ix_work_orders_org_created");
        e.HasIndex(x => x.CustomerPoLineId).HasDatabaseName("ix_work_orders_po_line");
        e.HasIndex(x => x.CustomerPoId).HasDatabaseName("ix_work_orders_po");

        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.CustomerPo).WithMany().HasForeignKey(x => x.CustomerPoId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<CustomerPoLine>().WithMany().HasForeignKey(x => x.CustomerPoLineId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Store).WithMany().HasForeignKey(x => x.StoreId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.MaterialStore).WithMany().HasForeignKey(x => x.MaterialStoreId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Materials).WithOne().HasForeignKey(x => x.WorkOrderId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class WorkOrderMaterialConfiguration : IEntityTypeConfiguration<WorkOrderMaterial>
{
    public void Configure(EntityTypeBuilder<WorkOrderMaterial> e)
    {
        e.ToTable(t => t.HasCheckConstraint("ck_work_order_materials_quantity", "quantity > 0"));
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Rate).HasPrecision(14, 4);
        e.Property(x => x.Amount).HasPrecision(16, 2);
        e.HasIndex(x => x.WorkOrderId).HasDatabaseName("ix_work_order_materials_wo");
        e.HasIndex(x => new { x.OrganizationId, x.ProductId }).HasDatabaseName("ix_work_order_materials_org_prod");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class SalesInvoiceConfiguration : IEntityTypeConfiguration<SalesInvoice>
{
    public void Configure(EntityTypeBuilder<SalesInvoice> e)
    {
        e.ToTable(t =>
        {
            t.HasCheckConstraint("ck_sales_invoices_status", In("status", DocStatus.All));
            t.HasCheckConstraint("ck_sales_invoices_due_date", "due_date >= invoice_date");
            t.HasCheckConstraint("ck_sales_invoices_type", In("invoice_type", InvoiceType.All));
            t.HasCheckConstraint("ck_sales_invoices_export",
                "(invoice_type = 'Domestic' AND currency_code IS NULL AND exchange_rate IS NULL AND export_tax_mode IS NULL) OR "
                + "(invoice_type = 'Export' AND currency_code IS NOT NULL AND exchange_rate > 0 AND " + In("export_tax_mode", ExportTaxMode.All) + ")");
        });
        e.Property(x => x.InvoiceType).HasMaxLength(10).HasDefaultValue(InvoiceType.Domestic);
        e.Property(x => x.CurrencyCode).HasMaxLength(3);
        e.Property(x => x.ExchangeRate).HasPrecision(12, 4);
        e.Property(x => x.ExportTaxMode).HasMaxLength(10);
        e.Property(x => x.PortOfLoading).HasMaxLength(100);
        e.Property(x => x.PortOfDischarge).HasMaxLength(100);
        e.Property(x => x.DestinationCountry).HasMaxLength(100);
        e.Property(x => x.ShippingBillNo).HasMaxLength(30);
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Number).HasMaxLength(20);
        e.Property(x => x.Status).HasMaxLength(20).HasDefaultValue(DocStatus.Draft);
        e.Property(x => x.BillingName).HasMaxLength(200);
        e.Property(x => x.BillingAddress).HasMaxLength(800);
        e.Property(x => x.BillingTaxId).HasMaxLength(20);
        e.Property(x => x.BillingState).HasMaxLength(100);
        e.Property(x => x.BillingCountry).HasMaxLength(100);
        e.Property(x => x.ShippingAddress).HasMaxLength(800);
        e.Property(x => x.Remarks).HasMaxLength(500);
        foreach (var p in new[] { nameof(SalesInvoice.SubTotal), nameof(SalesInvoice.DiscountTotal), nameof(SalesInvoice.TaxTotal),
                     nameof(SalesInvoice.RoundOff), nameof(SalesInvoice.GrandTotal), nameof(SalesInvoice.CostOfGoods) })
            e.Property(p).HasPrecision(16, 2);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);

        e.HasIndex(x => new { x.OrganizationId, x.Number }).IsUnique().HasDatabaseName("ux_sales_invoices_org_number");
        e.HasIndex(x => new { x.OrganizationId, x.CreatedAt }).IsDescending(false, true).HasDatabaseName("ix_sales_invoices_org_created");
        e.HasIndex(x => new { x.OrganizationId, x.CustomerId }).HasDatabaseName("ix_sales_invoices_org_customer");
        e.HasIndex(x => x.CustomerPoId).HasDatabaseName("ix_sales_invoices_po");
        e.HasIndex(x => x.DeliveryChallanId).HasDatabaseName("ix_sales_invoices_dc");
        e.HasOne(x => x.DeliveryChallan).WithMany().HasForeignKey(x => x.DeliveryChallanId).OnDelete(DeleteBehavior.Restrict);

        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.CustomerPo).WithMany().HasForeignKey(x => x.CustomerPoId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Store).WithMany().HasForeignKey(x => x.StoreId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.SalesInvoiceId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<PrintTemplate>().WithMany().HasForeignKey(x => x.PrintTemplateId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class PrintTemplateConfiguration : IEntityTypeConfiguration<PrintTemplate>
{
    public void Configure(EntityTypeBuilder<PrintTemplate> e)
    {
        e.ToTable(t =>
        {
            t.HasCheckConstraint("ck_print_templates_page_key", In("page_key", PrintablePages.All));
            t.HasCheckConstraint("ck_print_templates_version", "version >= 1");
            t.HasCheckConstraint("ck_print_templates_default_current", "NOT (is_default AND is_archived)");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.PageKey).HasMaxLength(64);
        e.Property(x => x.Name).HasMaxLength(100);
        e.Property(x => x.Body).HasMaxLength(Erp.Api.Services.PrintTemplateRules.MaxBodyLength);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.FamilyId, x.Version }).IsUnique().HasDatabaseName("ux_print_templates_family_version");
        // One default per organization and page (also stops two concurrent "set default" calls).
        e.HasIndex(x => new { x.OrganizationId, x.PageKey }).IsUnique().HasFilter("is_default")
            .HasDatabaseName("ux_print_templates_org_default");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class SalesInvoiceLineConfiguration : IEntityTypeConfiguration<SalesInvoiceLine>
{
    public void Configure(EntityTypeBuilder<SalesInvoiceLine> e)
    {
        e.ToTable(t =>
        {
            t.HasCheckConstraint("ck_sales_invoice_lines_quantity", "quantity > 0");
            t.HasCheckConstraint("ck_sales_invoice_lines_rates",
                "rate >= 0 AND discount_percent >= 0 AND discount_percent <= 100 AND tax_rate >= 0 AND tax_rate <= 100");
            t.HasCheckConstraint("ck_sales_invoice_lines_credited",
                "returned_qty >= 0 AND returned_qty <= quantity AND credited_amount >= 0 AND credited_amount <= amount");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.HsnCode).HasMaxLength(20);
        e.Property(x => x.ForeignRate).HasPrecision(14, 4);
        e.Property(x => x.Rate).HasPrecision(14, 2);
        e.Property(x => x.DiscountPercent).HasPrecision(5, 2);
        e.Property(x => x.Amount).HasPrecision(16, 2);
        e.Property(x => x.TaxRate).HasPrecision(5, 2);
        e.Property(x => x.TaxAmount).HasPrecision(16, 2);
        e.Property(x => x.Total).HasPrecision(16, 2);
        e.Property(x => x.CostRate).HasPrecision(14, 4);
        e.Property(x => x.CreditedAmount).HasPrecision(16, 2);
        e.HasIndex(x => x.SalesInvoiceId).HasDatabaseName("ix_sales_invoice_lines_invoice");
        e.HasIndex(x => new { x.OrganizationId, x.ProductId }).HasDatabaseName("ix_sales_invoice_lines_org_prod");
        e.HasIndex(x => x.CustomerPoLineId).HasDatabaseName("ix_sales_invoice_lines_po_line");
        e.HasIndex(x => x.DeliveryChallanLineId).HasDatabaseName("ix_sales_invoice_lines_dc_line");
        e.HasOne<DeliveryChallanLine>().WithMany().HasForeignKey(x => x.DeliveryChallanLineId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<CustomerPoLine>().WithMany().HasForeignKey(x => x.CustomerPoLineId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class SalesQuotationConfiguration : IEntityTypeConfiguration<SalesQuotation>
{
    public void Configure(EntityTypeBuilder<SalesQuotation> e)
    {
        e.ToTable("sales_quotations", t =>
        {
            t.HasCheckConstraint("ck_sales_quotations_status", In("status", QuotationStatus.All));
            t.HasCheckConstraint("ck_sales_quotations_approval", In("approval_status", ApprovalStatus.All));
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Number).HasMaxLength(30);
        e.Property(x => x.EnquiryRef).HasMaxLength(50);
        e.Property(x => x.PaymentTerms).HasMaxLength(200);
        e.Property(x => x.DeliveryTerms).HasMaxLength(200);
        e.Property(x => x.Remarks).HasMaxLength(500);
        e.Property(x => x.Status).HasMaxLength(20);
        e.Property(x => x.LostReason).HasMaxLength(500);
        e.Property(x => x.ApprovalStatus).HasMaxLength(20);
        e.Property(x => x.ApprovalRemarks).HasMaxLength(500);
        e.Property(x => x.SubTotal).HasPrecision(16, 2);
        e.Property(x => x.TaxTotal).HasPrecision(16, 2);
        e.Property(x => x.GrandTotal).HasPrecision(16, 2);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);

        e.HasIndex(x => new { x.OrganizationId, x.Number }).IsUnique().HasDatabaseName("ux_sales_quotations_org_number");
        e.HasIndex(x => new { x.OrganizationId, x.CreatedAt }).IsDescending(false, true).HasDatabaseName("ix_sales_quotations_org_created");
        e.HasIndex(x => new { x.OrganizationId, x.ApprovalStatus }).HasDatabaseName("ix_sales_quotations_org_approval");
        e.HasIndex(x => new { x.OrganizationId, x.CustomerId }).HasDatabaseName("ix_sales_quotations_org_customer");

        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.SalesQuotationId).OnDelete(DeleteBehavior.Cascade);
        e.HasIndex(x => x.EnquiryId).HasDatabaseName("ix_sales_quotations_enquiry");
        e.HasOne(x => x.Enquiry).WithMany().HasForeignKey(x => x.EnquiryId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class SalesQuotationLineConfiguration : IEntityTypeConfiguration<SalesQuotationLine>
{
    public void Configure(EntityTypeBuilder<SalesQuotationLine> e)
    {
        e.ToTable("sales_quotation_lines", t =>
        {
            t.HasCheckConstraint("ck_sales_quotation_lines_quantity", "quantity > 0");
            t.HasCheckConstraint("ck_sales_quotation_lines_rate", "rate >= 0 AND tax_rate >= 0 AND tax_rate <= 100");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Rate).HasPrecision(14, 2);
        e.Property(x => x.TaxRate).HasPrecision(5, 2);
        e.Property(x => x.Amount).HasPrecision(16, 2);
        e.Property(x => x.TaxAmount).HasPrecision(16, 2);
        e.HasIndex(x => x.SalesQuotationId).HasDatabaseName("ix_sales_quotation_lines_quotation");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class DeliveryChallanConfiguration : IEntityTypeConfiguration<DeliveryChallan>
{
    public void Configure(EntityTypeBuilder<DeliveryChallan> e)
    {
        e.ToTable("delivery_challans", t => t.HasCheckConstraint("ck_delivery_challans_status", In("status", DocStatus.All)));
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Number).HasMaxLength(30);
        e.Property(x => x.VehicleNo).HasMaxLength(30);
        e.Property(x => x.Transporter).HasMaxLength(100);
        e.Property(x => x.ShippingAddress).HasMaxLength(800);
        e.Property(x => x.Remarks).HasMaxLength(500);
        e.Property(x => x.Status).HasMaxLength(20);
        e.Property(x => x.TotalValue).HasPrecision(16, 2);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.Number }).IsUnique().HasDatabaseName("ux_delivery_challans_org_number");
        e.HasIndex(x => new { x.OrganizationId, x.CreatedAt }).IsDescending(false, true).HasDatabaseName("ix_delivery_challans_org_created");
        e.HasIndex(x => x.CustomerPoId).HasDatabaseName("ix_delivery_challans_po");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.CustomerPo).WithMany().HasForeignKey(x => x.CustomerPoId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Store).WithMany().HasForeignKey(x => x.StoreId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.DeliveryChallanId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class DeliveryChallanLineConfiguration : IEntityTypeConfiguration<DeliveryChallanLine>
{
    public void Configure(EntityTypeBuilder<DeliveryChallanLine> e)
    {
        e.ToTable("delivery_challan_lines", t =>
        {
            t.HasCheckConstraint("ck_delivery_challan_lines_quantity", "quantity > 0");
            t.HasCheckConstraint("ck_delivery_challan_lines_invoiced", "invoiced_qty >= 0 AND invoiced_qty <= quantity");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.CostRate).HasPrecision(14, 4);
        e.HasIndex(x => x.DeliveryChallanId).HasDatabaseName("ix_delivery_challan_lines_dc");
        e.HasIndex(x => x.CustomerPoLineId).HasDatabaseName("ix_delivery_challan_lines_po_line");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<CustomerPoLine>().WithMany().HasForeignKey(x => x.CustomerPoLineId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}
