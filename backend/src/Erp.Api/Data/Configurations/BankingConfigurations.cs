using Erp.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using static Erp.Api.Data.Configurations.StockEntryConfiguration;

namespace Erp.Api.Data.Configurations;

public sealed class BankAccountConfiguration : IEntityTypeConfiguration<BankAccount>
{
    public void Configure(EntityTypeBuilder<BankAccount> e)
    {
        e.ToTable("bank_accounts", t => t.HasCheckConstraint("ck_bank_accounts_type", In("account_type", BankAccountType.All)));
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Name).HasMaxLength(100);
        e.Property(x => x.AccountType).HasMaxLength(10);
        e.Property(x => x.BankName).HasMaxLength(100);
        e.Property(x => x.AccountNo).HasMaxLength(34);
        e.Property(x => x.Ifsc).HasMaxLength(11);
        e.Property(x => x.OpeningBalance).HasPrecision(16, 2);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.Name }).IsUnique().HasDatabaseName("ux_bank_accounts_org_name");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class BankTransactionConfiguration : IEntityTypeConfiguration<BankTransaction>
{
    public void Configure(EntityTypeBuilder<BankTransaction> e)
    {
        e.ToTable("bank_transactions", t =>
        {
            t.HasCheckConstraint("ck_bank_transactions_kind", In("kind", BankTransactionKind.All));
            t.HasCheckConstraint("ck_bank_transactions_mode", In("mode", PaymentMode.All));
            t.HasCheckConstraint("ck_bank_transactions_status", In("status", [DocStatus.Submitted, DocStatus.Cancelled]));
            t.HasCheckConstraint("ck_bank_transactions_amount", "amount > 0");
            // A transfer has two different accounts and nobody else; a receipt a customer or a head; a payment a vendor or a head.
            t.HasCheckConstraint("ck_bank_transactions_party",
                "CASE kind WHEN 'Transfer' THEN to_account_id IS NOT NULL AND to_account_id <> bank_account_id AND num_nonnulls(customer_id, vendor_id, head) = 0 " +
                "WHEN 'Receipt' THEN to_account_id IS NULL AND vendor_id IS NULL AND num_nonnulls(customer_id, head) = 1 " +
                "ELSE to_account_id IS NULL AND customer_id IS NULL AND num_nonnulls(vendor_id, head) = 1 END");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Number).HasMaxLength(30);
        e.Property(x => x.Kind).HasMaxLength(20);
        e.Property(x => x.Head).HasMaxLength(100);
        e.Property(x => x.PartyName).HasMaxLength(200);
        e.Property(x => x.Mode).HasMaxLength(20);
        e.Property(x => x.Reference).HasMaxLength(50);
        e.Property(x => x.Remarks).HasMaxLength(500);
        e.Property(x => x.Status).HasMaxLength(20);
        e.Property(x => x.Amount).HasPrecision(16, 2);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.Number }).IsUnique().HasDatabaseName("ux_bank_transactions_org_number");
        e.HasIndex(x => new { x.OrganizationId, x.Kind, x.CreatedAt }).IsDescending(false, false, true).HasDatabaseName("ix_bank_transactions_org_kind_created");
        e.HasIndex(x => new { x.BankAccountId, x.Date }).HasDatabaseName("ix_bank_transactions_account_date");
        e.HasIndex(x => new { x.ToAccountId, x.Date }).HasDatabaseName("ix_bank_transactions_to_account_date");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.BankAccount).WithMany().HasForeignKey(x => x.BankAccountId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.ToAccount).WithMany().HasForeignKey(x => x.ToAccountId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne(x => x.Vendor).WithMany().HasForeignKey(x => x.VendorId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Allocations).WithOne(x => x.BankTransaction).HasForeignKey(x => x.BankTransactionId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class BankAllocationConfiguration : IEntityTypeConfiguration<BankAllocation>
{
    public void Configure(EntityTypeBuilder<BankAllocation> e)
    {
        e.ToTable("bank_allocations", t =>
        {
            t.HasCheckConstraint("ck_bank_allocations_document", "num_nonnulls(sales_invoice_id, labour_invoice_id, purchase_bill_id, expense_bill_id) = 1");
            t.HasCheckConstraint("ck_bank_allocations_amount", "amount >= 0 AND deduction >= 0 AND amount + deduction > 0");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Amount).HasPrecision(16, 2);
        e.Property(x => x.Deduction).HasPrecision(16, 2);
        e.HasIndex(x => x.BankTransactionId).HasDatabaseName("ix_bank_allocations_transaction");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<SalesInvoice>().WithMany().HasForeignKey(x => x.SalesInvoiceId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<LabourInvoice>().WithMany().HasForeignKey(x => x.LabourInvoiceId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<PurchaseBill>().WithMany().HasForeignKey(x => x.PurchaseBillId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<ExpenseBill>().WithMany().HasForeignKey(x => x.ExpenseBillId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class ExpenseBillConfiguration : IEntityTypeConfiguration<ExpenseBill>
{
    public void Configure(EntityTypeBuilder<ExpenseBill> e)
    {
        e.ToTable("expense_bills", t => t.HasCheckConstraint("ck_expense_bills_status", In("status", [DocStatus.Submitted, DocStatus.Cancelled])));
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.VendorState).HasMaxLength(100);
        e.Property(x => x.VendorCountry).HasMaxLength(100);
        e.Property(x => x.Number).HasMaxLength(30);
        e.Property(x => x.Head).HasMaxLength(100);
        e.Property(x => x.VendorBillNo).HasMaxLength(50);
        e.Property(x => x.Remarks).HasMaxLength(500);
        e.Property(x => x.Status).HasMaxLength(20);
        foreach (var p in new[] { nameof(ExpenseBill.SubTotal), nameof(ExpenseBill.TaxTotal), nameof(ExpenseBill.RoundOff), nameof(ExpenseBill.GrandTotal) })
            e.Property(p).HasPrecision(16, 2);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.Number }).IsUnique().HasDatabaseName("ux_expense_bills_org_number");
        e.HasIndex(x => new { x.OrganizationId, x.CreatedAt }).IsDescending(false, true).HasDatabaseName("ix_expense_bills_org_created");
        // A vendor's bill is booked once; a cancelled booking frees its number.
        e.HasIndex(x => new { x.VendorId, x.VendorBillNo }).IsUnique().HasFilter("status <> 'Cancelled'").HasDatabaseName("ux_expense_bills_vendor_bill");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne(x => x.Vendor).WithMany().HasForeignKey(x => x.VendorId).OnDelete(DeleteBehavior.Restrict);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.ExpenseBillId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ExpenseBillLineConfiguration : IEntityTypeConfiguration<ExpenseBillLine>
{
    public void Configure(EntityTypeBuilder<ExpenseBillLine> e)
    {
        e.ToTable("expense_bill_lines", t => t.HasCheckConstraint("ck_expense_bill_lines_amount", "amount > 0 AND tax_rate >= 0"));
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Description).HasMaxLength(200);
        e.Property(x => x.SacCode).HasMaxLength(8);
        e.Property(x => x.Amount).HasPrecision(16, 2);
        e.Property(x => x.TaxRate).HasPrecision(5, 2);
        e.Property(x => x.TaxAmount).HasPrecision(16, 2);
        e.HasIndex(x => x.ExpenseBillId).HasDatabaseName("ix_expense_bill_lines_bill");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}
