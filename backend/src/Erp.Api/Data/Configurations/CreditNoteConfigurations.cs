using Erp.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using static Erp.Api.Data.Configurations.StockEntryConfiguration;

namespace Erp.Api.Data.Configurations;

public sealed class CreditNoteConfiguration : IEntityTypeConfiguration<CreditNote>
{
    public void Configure(EntityTypeBuilder<CreditNote> e)
    {
        e.ToTable("credit_notes", t =>
        {
            t.HasCheckConstraint("ck_credit_notes_status", In("status", DocStatus.All));
            t.HasCheckConstraint("ck_credit_notes_kind", In("kind", CreditNoteKind.All));
            t.HasCheckConstraint("ck_credit_notes_store", $"kind <> '{CreditNoteKind.SalesReturn}' OR store_id IS NOT NULL");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Number).HasMaxLength(30);
        e.Property(x => x.Kind).HasMaxLength(20);
        e.Property(x => x.Reason).HasMaxLength(200);
        e.Property(x => x.Remarks).HasMaxLength(500);
        e.Property(x => x.Status).HasMaxLength(20);
        foreach (var p in new[] { nameof(CreditNote.SubTotal), nameof(CreditNote.TaxTotal), nameof(CreditNote.RoundOff), nameof(CreditNote.GrandTotal) })
            e.Property(p).HasPrecision(16, 2);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);

        e.HasIndex(x => new { x.OrganizationId, x.Number }).IsUnique().HasDatabaseName("ux_credit_notes_org_number");
        e.HasIndex(x => new { x.OrganizationId, x.CreatedAt }).IsDescending(false, true).HasDatabaseName("ix_credit_notes_org_created");

        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Store).WithMany().HasForeignKey(x => x.StoreId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.CreditNoteId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class CreditNoteLineConfiguration : IEntityTypeConfiguration<CreditNoteLine>
{
    public void Configure(EntityTypeBuilder<CreditNoteLine> e)
    {
        e.ToTable("credit_note_lines", t =>
        {
            t.HasCheckConstraint("ck_credit_note_lines_quantity", "quantity > 0");
            t.HasCheckConstraint("ck_credit_note_lines_rates",
                "rate >= 0 AND discount_percent >= 0 AND discount_percent <= 100 AND tax_rate >= 0 AND tax_rate <= 100");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Rate).HasPrecision(14, 2);
        e.Property(x => x.DiscountPercent).HasPrecision(5, 2);
        e.Property(x => x.TaxRate).HasPrecision(5, 2);
        e.Property(x => x.Amount).HasPrecision(16, 2);
        e.Property(x => x.TaxAmount).HasPrecision(16, 2);
        e.Property(x => x.CostRate).HasPrecision(14, 4);
        e.HasIndex(x => x.CreditNoteId).HasDatabaseName("ix_credit_note_lines_note");
        e.HasIndex(x => x.SalesInvoiceId).HasDatabaseName("ix_credit_note_lines_invoice");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<SalesInvoiceLine>().WithMany().HasForeignKey(x => x.SalesInvoiceLineId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<SalesInvoice>().WithMany().HasForeignKey(x => x.SalesInvoiceId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}
