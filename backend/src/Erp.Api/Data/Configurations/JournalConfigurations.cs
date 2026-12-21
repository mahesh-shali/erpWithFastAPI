using Erp.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using static Erp.Api.Data.Configurations.StockEntryConfiguration;

namespace Erp.Api.Data.Configurations;

public sealed class LedgerAccountConfiguration : IEntityTypeConfiguration<LedgerAccount>
{
    public void Configure(EntityTypeBuilder<LedgerAccount> e)
    {
        e.ToTable("ledger_accounts", t => t.HasCheckConstraint("ck_ledger_accounts_group", In("ledger_group", LedgerGroups.ForOwn)));
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Name).HasMaxLength(100);
        e.Property(x => x.LedgerGroup).HasMaxLength(40);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.Name }).IsUnique().HasDatabaseName("ux_ledger_accounts_org_name");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class JournalVoucherConfiguration : IEntityTypeConfiguration<JournalVoucher>
{
    public void Configure(EntityTypeBuilder<JournalVoucher> e)
    {
        e.ToTable("journal_vouchers", t =>
        {
            t.HasCheckConstraint("ck_journal_vouchers_status", In("status", [DocStatus.Submitted, DocStatus.Cancelled]));
            t.HasCheckConstraint("ck_journal_vouchers_total", "total > 0");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.Number).HasMaxLength(30);
        e.Property(x => x.Narration).HasMaxLength(500);
        e.Property(x => x.Status).HasMaxLength(20);
        e.Property(x => x.Total).HasPrecision(16, 2);
        e.Property(x => x.CreatedAt).HasDefaultValueSql(Sql.Now);
        e.HasIndex(x => new { x.OrganizationId, x.Number }).IsUnique().HasDatabaseName("ux_journal_vouchers_org_number");
        e.HasIndex(x => new { x.OrganizationId, x.Date }).HasDatabaseName("ix_journal_vouchers_org_date");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.JournalVoucherId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class JournalLineConfiguration : IEntityTypeConfiguration<JournalLine>
{
    public void Configure(EntityTypeBuilder<JournalLine> e)
    {
        e.ToTable("journal_lines", t =>
        {
            t.HasCheckConstraint("ck_journal_lines_ledger", "num_nonnulls(customer_id, vendor_id, ledger_account_id, account_key) = 1");
            t.HasCheckConstraint("ck_journal_lines_amount", "debit >= 0 AND credit >= 0 AND (debit = 0) <> (credit = 0)");
        });
        e.Property(x => x.Id).HasDefaultValueSql(Sql.NewUuid);
        e.Property(x => x.AccountKey).HasMaxLength(120);
        e.Property(x => x.Debit).HasPrecision(16, 2);
        e.Property(x => x.Credit).HasPrecision(16, 2);
        e.HasIndex(x => x.JournalVoucherId).HasDatabaseName("ix_journal_lines_voucher");
        e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<Vendor>().WithMany().HasForeignKey(x => x.VendorId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<LedgerAccount>().WithMany().HasForeignKey(x => x.LedgerAccountId).OnDelete(DeleteBehavior.Restrict);
    }
}
