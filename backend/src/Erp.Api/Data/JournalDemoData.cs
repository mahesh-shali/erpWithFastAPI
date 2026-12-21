using Erp.Api.Infrastructure;
using Erp.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Data;

/// <summary>
/// Two journal vouchers for the GST demo organization (dev only, part of <c>--seed</c>): the owner's capital against the bank accounts'
/// opening balances, so no difference is left, and an audit fee set aside. Runs while that organization has bank accounts but no voucher.
/// </summary>
public static class JournalDemoData
{
    public static async Task SeedAsync(DbContextOptions<ErpDbContext> options, TimeProvider clock, ILogger log, CancellationToken ct)
    {
        Guid userId;
        await using (var lookup = new ErpDbContext(options, new FixedTenantContext(GstDemoData.OrgId)))
            userId = await lookup.Users.Where(u => u.Email == GstDemoData.Email).Select(u => u.Id).FirstOrDefaultAsync(ct);
        if (userId == default) return;
        var tenant = new FixedTenantContext(GstDemoData.OrgId, userId);
        await using var db = new ErpDbContext(options, tenant);
        var accounts = await db.BankAccounts.AsNoTracking().ToListAsync(ct);
        var opening = accounts.Sum(a => a.OpeningBalance);
        if (opening <= 0 || await db.JournalVouchers.AnyAsync(ct) || await db.LedgerAccounts.AnyAsync(ct)) return;

        var journal = new JournalService(db, new StockPosting(db, tenant, clock), tenant, clock);
        async Task<string> Ledger(string name, string group) => (await journal.SaveLedgerAsync(null, new(name, group), ct)).Key;
        var capital = await Ledger("Owner's capital", "Capital Account");
        var fees = await Ledger("Audit fees", "Indirect Expenses");
        var provision = await Ledger("Provision for audit fees", "Provisions");
        var start = accounts.Min(a => a.OpeningDate);
        await journal.CreateAsync(new(start, "Owner's capital in the bank and cash box at the start",
            [new(AccountingBooks.OpeningDifferenceKey, opening, 0), new(capital, 0, opening)]), ct);
        await journal.CreateAsync(new(start.AddMonths(1), "Audit fee of the year set aside", [new(fees, 10_000, 0), new(provision, 0, 10_000)]), ct);
        log.LogInformation("Seeded journal voucher demo data: sign in as {Email}", GstDemoData.Email);
    }
}
