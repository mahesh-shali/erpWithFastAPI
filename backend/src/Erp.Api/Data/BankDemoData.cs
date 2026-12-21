using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Erp.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Data;

/// <summary>
/// Dummy bank transactions for the GST demo organization (dev only, part of <c>--seed</c>), on top of <see cref="GstDemoData"/>'s
/// invoices and bills. A step of its own, because that organization may already exist. It runs only while there is no bank
/// account. Closing figures: HDFC Current ₹2,74,579 in the books and ₹2,89,129 at the bank; Cash box ₹23,150.
/// </summary>
public static class BankDemoData
{
    public static async Task SeedAsync(DbContextOptions<ErpDbContext> options, TimeProvider clock, ILogger log, CancellationToken ct)
    {
        Guid userId;
        await using (var lookup = new ErpDbContext(options, new FixedTenantContext(GstDemoData.OrgId)))
            userId = await lookup.Users.Where(u => u.Email == GstDemoData.Email).Select(u => u.Id).FirstOrDefaultAsync(ct);
        if (userId == default) return;
        var tenant = new FixedTenantContext(GstDemoData.OrgId, userId);
        await using var db = new ErpDbContext(options, tenant);
        if (await db.BankAccounts.AnyAsync(ct)) return;

        var posting = new StockPosting(db, tenant, clock);
        var banking = new BankingService(db, posting, tenant, clock);
        var bills = new ExpenseBillService(db, posting, tenant, clock);

        var open = await banking.OpenItemsAsync(BankTransactionKind.Receipt, null, ct);
        var owed = await banking.OpenItemsAsync(BankTransactionKind.Payment, null, ct);
        OpenItemDto? Find(IEnumerable<OpenItemDto> items, string kind, string party, decimal outstanding) =>
            items.FirstOrDefault(i => i.Kind == kind && i.Party == party && i.Outstanding == outstanding);
        var bengaluru = Find(open, SettlementKind.SalesInvoice, "Karnataka Irrigation Ltd", 86_765);
        var pune = Find(open, SettlementKind.SalesInvoice, "Pune Pumps Pvt Ltd", 72_000);
        var labour = Find(open, SettlementKind.LabourInvoice, "Pune Pumps Pvt Ltd", 8_260);
        var steel = Find(owed, SettlementKind.PurchaseBill, "Chennai Steel Mills", 134_874);
        var farm = await db.Customers.Where(c => c.Name == "Anand Farms").Select(c => c.Id).FirstOrDefaultAsync(ct);
        if (bengaluru is null || pune is null || labour is null || steel is null || farm == default)
        {
            log.LogWarning("The GST demo organization was changed by hand; no bank demo data added.");
            return;
        }

        var first = new DateOnly(bengaluru.Date.Year, bengaluru.Date.Month, 1);
        var (second, next) = (first.AddDays(1), first.AddMonths(1));
        var landlord = new Vendor { Id = Guid.NewGuid(), Name = "Bhosari Estates", City = "Pune", State = "Maharashtra", Country = "India", PaymentTermsDays = 15 };
        var power = new Vendor { Id = Guid.NewGuid(), Name = "City Power Supply", City = "Pune", State = "Maharashtra", Country = "India", PaymentTermsDays = 20 };
        db.Vendors.AddRange(landlord, power);
        await db.SaveChangesAsync(ct);

        var bank = (await banking.SaveAccountAsync(null, new("HDFC Current", BankAccountType.Bank, "HDFC Bank", "50200000000000", "HDFC0000000", 250_000, first), ct)).Id;
        var cash = (await banking.SaveAccountAsync(null, new("Cash box", BankAccountType.Cash, null, null, null, 10_000, first), ct)).Id;

        Task<MoneyDto> Receive(DateOnly date, Guid? party, string? head, string mode, string? reference, decimal amount, params AllocationRequest[] against) =>
            banking.RecordAsync(BankTransactionKind.Receipt, new(bank, date, party, head, null, mode, reference, amount, null, against), ct);
        Task<MoneyDto> Pay(Guid account, DateOnly date, Guid? party, string? head, string mode, string? reference, decimal amount, params AllocationRequest[] against) =>
            banking.RecordAsync(BankTransactionKind.Payment, new(account, date, party, head, null, mode, reference, amount, null, against), ct);
        Task Tick(Guid id, DateOnly on) => banking.ClearAsync(id, new(bank, on), ct);

        var full = await Receive(second, bengaluru.PartyId, null, "NEFT", "UTR0001", 86_765, new AllocationRequest(bengaluru.Kind, bengaluru.DocumentId, 86_765, 0));
        await Tick(full.Id, second);
        // Part payment of an invoice, and the labour invoice less 2% TDS.
        await Receive(next, pune.PartyId, null, "RTGS", "UTR0002", 60_000,
            new AllocationRequest(labour.Kind, labour.DocumentId, 8_120, 140), new AllocationRequest(pune.Kind, pune.DocumentId, 51_880, 0));
        await Receive(next, farm, null, "UPI", "UPI0003", 25_000);                                        // an advance, to try "Adjust"
        await Receive(next, null, "Interest received", "NEFT", null, 450);

        var rent = await bills.CreateAsync(new(landlord.Id, "Rent", second, "BE/112", first, null, null, [new("Factory rent for the month", "997212", 30_000, 18)]), ct);
        await bills.CreateAsync(new(power.Id, "Electricity", next, "CPS-88213", next, null, null, [new("Power for last month", null, 12_450, 0)]), ct); // still to pay
        await Pay(bank, next, steel.PartyId, null, "Cheque", "000417", 100_000, new AllocationRequest(steel.Kind, steel.DocumentId, 100_000, 0)); // not cashed yet
        var rentPaid = await Pay(bank, second, landlord.Id, null, "NEFT", "UTR0005", 32_400, new AllocationRequest(SettlementKind.ExpenseBill, rent.Id, 32_400, 3_000)); // TDS 10%
        await Tick(rentPaid.Id, second);
        await Tick((await Pay(bank, second, null, "Bank charges", "Auto debit", null, 236)).Id, second);
        await Tick(await banking.TransferAsync(new(bank, cash, second, "Cheque", 15_000, "000418", "Cash for the office"), ct), second);
        await Pay(cash, next, null, "Tea and stationery", "Cash", null, 1_850);
        log.LogInformation("Seeded bank demo data: sign in as {Email}", GstDemoData.Email);
    }
}
