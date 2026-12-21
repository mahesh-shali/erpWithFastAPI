using Erp.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using static Erp.Api.Data.Configurations.StockEntryConfiguration;

namespace Erp.Api.Data.Configurations;

public sealed class PurchaseOrderConfiguration : IEntityTypeConfiguration<PurchaseOrder>
{
    public void Configure(EntityTypeBuilder<PurchaseOrder> e)
    {
        e.ToTable("purchase_orders", t =>
        {
            t.HasCheckConstraint("ck_purchase_orders_status", In("status", PurchaseOrderStatus.All));
            t.HasCheckConstraint("ck_purchase_orders_approval", In("approval_status", ApprovalStatus.All));
            t.HasCheckConstraint("ck_purchase_orders_type", In("po_type", PurchaseOrderType.All));
            t.HasCheckConstraint("ck_purchase_orders_charges",
                "freight >= 0 AND packing_forwarding >= 0 AND insurance >= 0 AND other_charges >= 0");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Number).HasMaxLength(30);
        e.Property(x => x.PoType).HasMaxLength(20);
        e.Property(x => x.VendorQuoteRef).HasMaxLength(50);
        e.Property(x => x.PaymentTerms).HasMaxLength(200);
        e.Property(x => x.DeliveryTerms).HasMaxLength(200);
        e.Property(x => x.Remarks).HasMaxLength(500);
        e.Property(x => x.Status).HasMaxLength(20);
        e.Property(x => x.ApprovalStatus).HasMaxLength(20);
        e.Property(x => x.ApprovalRemarks).HasMaxLength(500);
        foreach (var p in new[] { nameof(PurchaseOrder.GrossTotal), nameof(PurchaseOrder.DiscountTotal), nameof(PurchaseOrder.SubTotal),
                     nameof(PurchaseOrder.Freight), nameof(PurchaseOrder.PackingForwarding), nameof(PurchaseOrder.Insurance),
                     nameof(PurchaseOrder.TaxTotal), nameof(PurchaseOrder.OtherCharges), nameof(PurchaseOrder.RoundOff),
                     nameof(PurchaseOrder.GrandTotal) })
            e.Property(p).HasPrecision(16, 2);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);

        e.HasIndex(x => new { x.OrganizationId, x.Number }).IsUnique().HasDatabaseName("ux_purchase_orders_org_number");
        e.HasIndex(x => new { x.OrganizationId, x.CreatedAt }).IsDescending(false, true).HasDatabaseName("ix_purchase_orders_org_created");
        e.HasIndex(x => new { x.OrganizationId, x.VendorId }).HasDatabaseName("ix_purchase_orders_org_vendor");
        e.HasIndex(x => new { x.OrganizationId, x.ApprovalStatus }).HasDatabaseName("ix_purchase_orders_org_approval");

        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Vendor).WithMany().HasForeignKey(x => x.VendorId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.PurchaseOrderId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class PurchaseOrderLineConfiguration : IEntityTypeConfiguration<PurchaseOrderLine>
{
    public void Configure(EntityTypeBuilder<PurchaseOrderLine> e)
    {
        e.ToTable("purchase_order_lines", t =>
        {
            t.HasCheckConstraint("ck_purchase_order_lines_quantity", "quantity > 0");
            t.HasCheckConstraint("ck_purchase_order_lines_rate",
                "rate >= 0 AND discount_percent >= 0 AND discount_percent <= 100 AND tax_rate >= 0 AND tax_rate <= 100");
            t.HasCheckConstraint("ck_purchase_order_lines_received", "received_qty >= 0");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Rate).HasPrecision(14, 2);
        e.Property(x => x.DiscountPercent).HasPrecision(5, 2);
        e.Property(x => x.TaxRate).HasPrecision(5, 2);
        e.Property(x => x.Amount).HasPrecision(16, 2);
        e.Property(x => x.TaxAmount).HasPrecision(16, 2);
        e.HasIndex(x => x.PurchaseOrderId).HasDatabaseName("ix_purchase_order_lines_po");
        e.HasIndex(x => new { x.OrganizationId, x.ProductId }).HasDatabaseName("ix_purchase_order_lines_org_prod");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class GoodsReceiptConfiguration : IEntityTypeConfiguration<GoodsReceipt>
{
    public void Configure(EntityTypeBuilder<GoodsReceipt> e)
    {
        e.ToTable("goods_receipts", t =>
        {
            t.HasCheckConstraint("ck_goods_receipts_status", In("status", DocStatus.All));
            t.HasCheckConstraint("ck_goods_receipts_inspection_status", In("inspection_status", InspectionStatus.All));
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Number).HasMaxLength(30);
        e.Property(x => x.VendorDocNo).HasMaxLength(50);
        e.Property(x => x.VehicleNo).HasMaxLength(20);
        e.Property(x => x.Remarks).HasMaxLength(500);
        e.Property(x => x.Status).HasMaxLength(20);
        e.Property(x => x.InspectionStatus).HasMaxLength(20).HasDefaultValue(InspectionStatus.Pending);
        e.Property(x => x.InspectionRemarks).HasMaxLength(500);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);

        e.HasIndex(x => new { x.OrganizationId, x.Number }).IsUnique().HasDatabaseName("ux_goods_receipts_org_number");
        e.HasIndex(x => new { x.OrganizationId, x.CreatedAt }).IsDescending(false, true).HasDatabaseName("ix_goods_receipts_org_created");
        e.HasIndex(x => x.PurchaseOrderId).HasDatabaseName("ix_goods_receipts_po");

        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.PurchaseOrder).WithMany().HasForeignKey(x => x.PurchaseOrderId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Vendor).WithMany().HasForeignKey(x => x.VendorId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.GoodsReceiptId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class GoodsReceiptLineConfiguration : IEntityTypeConfiguration<GoodsReceiptLine>
{
    public void Configure(EntityTypeBuilder<GoodsReceiptLine> e)
    {
        e.ToTable("goods_receipt_lines", t =>
        {
            t.HasCheckConstraint("ck_goods_receipt_lines_quantity", "quantity > 0");
            t.HasCheckConstraint("ck_goods_receipt_lines_inspection",
                "accepted_qty >= 0 AND rejected_qty >= 0 AND accepted_qty + rejected_qty <= quantity");
            t.HasCheckConstraint("ck_goods_receipt_lines_credited", "credited_qty >= 0 AND credited_qty <= accepted_qty");
            t.HasCheckConstraint("ck_goods_receipt_lines_billed", "billed_qty >= 0 AND billed_qty <= accepted_qty");
            t.HasCheckConstraint("ck_goods_receipt_lines_returned", "returned_qty >= 0 AND returned_qty <= rejected_qty");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Remarks).HasMaxLength(200);
        e.Property(x => x.RejectionReason).HasMaxLength(200);
        e.HasIndex(x => x.GoodsReceiptId).HasDatabaseName("ix_goods_receipt_lines_grn");
        e.HasIndex(x => x.PurchaseOrderLineId).HasDatabaseName("ix_goods_receipt_lines_po_line");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<PurchaseOrderLine>().WithMany().HasForeignKey(x => x.PurchaseOrderLineId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class StoreCreditNoteConfiguration : IEntityTypeConfiguration<StoreCreditNote>
{
    public void Configure(EntityTypeBuilder<StoreCreditNote> e)
    {
        e.ToTable("store_credit_notes", t => t.HasCheckConstraint("ck_store_credit_notes_status", In("status", DocStatus.All)));
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Number).HasMaxLength(30);
        e.Property(x => x.Remarks).HasMaxLength(500);
        e.Property(x => x.Status).HasMaxLength(20);
        e.Property(x => x.TotalValue).HasPrecision(16, 2);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);

        e.HasIndex(x => new { x.OrganizationId, x.Number }).IsUnique().HasDatabaseName("ux_store_credit_notes_org_number");
        e.HasIndex(x => new { x.OrganizationId, x.CreatedAt }).IsDescending(false, true).HasDatabaseName("ix_store_credit_notes_org_created");
        e.HasIndex(x => x.GoodsReceiptId).HasDatabaseName("ix_store_credit_notes_grn");

        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.GoodsReceipt).WithMany().HasForeignKey(x => x.GoodsReceiptId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Vendor).WithMany().HasForeignKey(x => x.VendorId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Store).WithMany().HasForeignKey(x => x.StoreId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.StoreCreditNoteId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class StoreCreditNoteLineConfiguration : IEntityTypeConfiguration<StoreCreditNoteLine>
{
    public void Configure(EntityTypeBuilder<StoreCreditNoteLine> e)
    {
        e.ToTable("store_credit_note_lines", t => t.HasCheckConstraint("ck_store_credit_note_lines_quantity", "quantity > 0"));
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Rate).HasPrecision(14, 4);
        e.Property(x => x.Amount).HasPrecision(16, 2);
        e.HasIndex(x => x.StoreCreditNoteId).HasDatabaseName("ix_store_credit_note_lines_scn");
        e.HasIndex(x => x.GoodsReceiptLineId).HasDatabaseName("ix_store_credit_note_lines_grn_line");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<GoodsReceiptLine>().WithMany().HasForeignKey(x => x.GoodsReceiptLineId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class PurchaseBillConfiguration : IEntityTypeConfiguration<PurchaseBill>
{
    public void Configure(EntityTypeBuilder<PurchaseBill> e)
    {
        e.ToTable("purchase_bills", t =>
        {
            t.HasCheckConstraint("ck_purchase_bills_status", In("status", DocStatus.All));
            t.HasCheckConstraint("ck_purchase_bills_charges", "freight >= 0 AND packing_forwarding >= 0 AND insurance >= 0 AND other_charges >= 0");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.VendorState).HasMaxLength(100);
        e.Property(x => x.VendorCountry).HasMaxLength(100);
        e.Property(x => x.Number).HasMaxLength(30);
        e.Property(x => x.VendorInvoiceNo).HasMaxLength(50);
        e.Property(x => x.Remarks).HasMaxLength(500);
        e.Property(x => x.Status).HasMaxLength(20);
        foreach (var p in new[] { nameof(PurchaseBill.GrossTotal), nameof(PurchaseBill.DiscountTotal), nameof(PurchaseBill.SubTotal),
                     nameof(PurchaseBill.Freight), nameof(PurchaseBill.PackingForwarding), nameof(PurchaseBill.Insurance),
                     nameof(PurchaseBill.TaxTotal), nameof(PurchaseBill.OtherCharges), nameof(PurchaseBill.RoundOff), nameof(PurchaseBill.GrandTotal) })
            e.Property(p).HasPrecision(16, 2);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);

        e.HasIndex(x => new { x.OrganizationId, x.Number }).IsUnique().HasDatabaseName("ux_purchase_bills_org_number");
        e.HasIndex(x => new { x.OrganizationId, x.CreatedAt }).IsDescending(false, true).HasDatabaseName("ix_purchase_bills_org_created");
        e.HasIndex(x => new { x.VendorId, x.VendorInvoiceNo }).HasDatabaseName("ix_purchase_bills_vendor_invoice");

        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Vendor).WithMany().HasForeignKey(x => x.VendorId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.PurchaseBillId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class PurchaseBillLineConfiguration : IEntityTypeConfiguration<PurchaseBillLine>
{
    public void Configure(EntityTypeBuilder<PurchaseBillLine> e)
    {
        e.ToTable("purchase_bill_lines", t =>
        {
            t.HasCheckConstraint("ck_purchase_bill_lines_quantity", "quantity > 0");
            t.HasCheckConstraint("ck_purchase_bill_lines_debited", "debited_amount >= 0 AND debited_amount <= amount");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Rate).HasPrecision(14, 2);
        e.Property(x => x.DiscountPercent).HasPrecision(5, 2);
        e.Property(x => x.TaxRate).HasPrecision(5, 2);
        e.Property(x => x.Amount).HasPrecision(16, 2);
        e.Property(x => x.TaxAmount).HasPrecision(16, 2);
        e.Property(x => x.DebitedAmount).HasPrecision(16, 2);
        e.HasIndex(x => x.PurchaseBillId).HasDatabaseName("ix_purchase_bill_lines_bill");
        e.HasIndex(x => x.GoodsReceiptLineId).HasDatabaseName("ix_purchase_bill_lines_grn_line");
        e.HasIndex(x => x.GoodsReceiptId).HasDatabaseName("ix_purchase_bill_lines_grn");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<GoodsReceiptLine>().WithMany().HasForeignKey(x => x.GoodsReceiptLineId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<GoodsReceipt>().WithMany().HasForeignKey(x => x.GoodsReceiptId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<PurchaseOrderLine>().WithMany().HasForeignKey(x => x.PurchaseOrderLineId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class DebitNoteConfiguration : IEntityTypeConfiguration<DebitNote>
{
    public void Configure(EntityTypeBuilder<DebitNote> e)
    {
        e.ToTable("debit_notes", t =>
        {
            t.HasCheckConstraint("ck_debit_notes_status", In("status", DocStatus.All));
            t.HasCheckConstraint("ck_debit_notes_kind", In("kind", DebitNoteKind.All));
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.VendorState).HasMaxLength(100);
        e.Property(x => x.VendorCountry).HasMaxLength(100);
        e.Property(x => x.Number).HasMaxLength(30);
        e.Property(x => x.Kind).HasMaxLength(20);
        e.Property(x => x.Reason).HasMaxLength(200);
        e.Property(x => x.Remarks).HasMaxLength(500);
        e.Property(x => x.Status).HasMaxLength(20);
        foreach (var p in new[] { nameof(DebitNote.SubTotal), nameof(DebitNote.TaxTotal), nameof(DebitNote.RoundOff), nameof(DebitNote.GrandTotal) })
            e.Property(p).HasPrecision(16, 2);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);

        e.HasIndex(x => new { x.OrganizationId, x.Number }).IsUnique().HasDatabaseName("ux_debit_notes_org_number");
        e.HasIndex(x => new { x.OrganizationId, x.CreatedAt }).IsDescending(false, true).HasDatabaseName("ix_debit_notes_org_created");

        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Vendor).WithMany().HasForeignKey(x => x.VendorId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.DebitNoteId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class DebitNoteLineConfiguration : IEntityTypeConfiguration<DebitNoteLine>
{
    public void Configure(EntityTypeBuilder<DebitNoteLine> e)
    {
        e.ToTable("debit_note_lines", t =>
        {
            t.HasCheckConstraint("ck_debit_note_lines_quantity", "quantity > 0");
            t.HasCheckConstraint("ck_debit_note_lines_source", "(goods_receipt_line_id IS NULL) <> (purchase_bill_line_id IS NULL)");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Rate).HasPrecision(14, 2);
        e.Property(x => x.DiscountPercent).HasPrecision(5, 2);
        e.Property(x => x.TaxRate).HasPrecision(5, 2);
        e.Property(x => x.Amount).HasPrecision(16, 2);
        e.Property(x => x.TaxAmount).HasPrecision(16, 2);
        e.HasIndex(x => x.DebitNoteId).HasDatabaseName("ix_debit_note_lines_note");
        e.HasIndex(x => x.SourceDocumentId).HasDatabaseName("ix_debit_note_lines_source");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<GoodsReceiptLine>().WithMany().HasForeignKey(x => x.GoodsReceiptLineId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<PurchaseBillLine>().WithMany().HasForeignKey(x => x.PurchaseBillLineId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class SubcontractChallanConfiguration : IEntityTypeConfiguration<SubcontractChallan>
{
    public void Configure(EntityTypeBuilder<SubcontractChallan> e)
    {
        e.ToTable("subcontract_challans", t => t.HasCheckConstraint("ck_subcontract_challans_status", In("status", DocStatus.All)));
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Number).HasMaxLength(30);
        e.Property(x => x.VehicleNo).HasMaxLength(30);
        e.Property(x => x.Remarks).HasMaxLength(500);
        e.Property(x => x.Status).HasMaxLength(20);
        e.Property(x => x.TotalValue).HasPrecision(16, 2);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);

        e.HasIndex(x => new { x.OrganizationId, x.Number }).IsUnique().HasDatabaseName("ux_subcontract_challans_org_number");
        e.HasIndex(x => new { x.OrganizationId, x.CreatedAt }).IsDescending(false, true).HasDatabaseName("ix_subcontract_challans_org_created");
        e.HasIndex(x => x.PurchaseOrderId).HasDatabaseName("ix_subcontract_challans_po");

        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.PurchaseOrder).WithMany().HasForeignKey(x => x.PurchaseOrderId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Vendor).WithMany().HasForeignKey(x => x.VendorId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Store).WithMany().HasForeignKey(x => x.StoreId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.SubcontractChallanId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class SubcontractChallanLineConfiguration : IEntityTypeConfiguration<SubcontractChallanLine>
{
    public void Configure(EntityTypeBuilder<SubcontractChallanLine> e)
    {
        e.ToTable("subcontract_challan_lines", t => t.HasCheckConstraint("ck_subcontract_challan_lines_quantity", "quantity > 0"));
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Rate).HasPrecision(14, 4);
        e.Property(x => x.Amount).HasPrecision(16, 2);
        e.Property(x => x.Remarks).HasMaxLength(200);
        e.HasIndex(x => x.SubcontractChallanId).HasDatabaseName("ix_subcontract_challan_lines_challan");
        e.HasIndex(x => x.PurchaseOrderLineId).HasDatabaseName("ix_subcontract_challan_lines_po_line");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<PurchaseOrderLine>().WithMany().HasForeignKey(x => x.PurchaseOrderLineId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}
