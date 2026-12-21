using System.Globalization;
using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;

namespace Erp.Api.Services;

public interface IFinancialStatementService
{
    /// <summary>Both dates in one financial year.</summary>
    Task<ProfitAndLossDto> ProfitAndLossAsync(DateOnly from, DateOnly to, CancellationToken ct);
    Task<BalanceSheetDto> BalanceSheetAsync(DateOnly date, CancellationToken ct);
}

/// <summary>
/// Accounts › Profit &amp; Loss and Balance Sheet: the General Ledger's balances plus the value of the stock (<see cref="StockValues"/>). Nothing is stored.
/// Both use the same two sources, so the balance sheet's two sides are equal and its profit is the one of the profit and loss.
/// </summary>
public sealed class FinancialStatementService(ErpDbContext db, ITenantContext tenant) : IFinancialStatementService
{
    public const string ProfitThisYearKey = "profit-this-year";
    private static readonly NumberFormatInfo India = new() { NumberGroupSizes = [3, 2] };   // the API runs without cultures

    public async Task<ProfitAndLossDto> ProfitAndLossAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var accounts = await GeneralLedgerService.LoadAsync(db, tenant.OrganizationId, from, to, ct);
        var stock = await StockValues.LoadAsync(db, ct);
        StockValue before = stock(from.AddDays(-1)), after = stock(to);

        // Sign −1: credits positive (income); 1: debits positive (costs).
        StatementGroupDto Of(string group, int sign) => Group(group, accounts.Where(a => a.Ledger.Group == group)
            .Select(a => new StatementLineDto(a.Ledger.Key, a.Ledger.Name, sign * (a.Closing - a.Opening))));
        var income = Shown(Of("Sales Accounts", -1), Of("Direct Incomes", -1));
        var costs = Shown(
            Group("Opening stock", StockLines(before, 1)),
            Group("Stock put in without a purchase", [new(null, "Stock put in without a purchase", after.PutIn - before.PutIn)]),
            Of("Purchase Accounts", 1),
            Group("Goods received, not billed yet", [new(null, "Change in goods received, not billed yet", after.ReceivedNotBilled - before.ReceivedNotBilled)]),
            Of("Direct Expenses", 1),
            Group("Less: closing stock", StockLines(after, -1)));
        var gross = income.Sum(g => g.Amount) - costs.Sum(g => g.Amount);
        var other = Shown(Of("Indirect Incomes", -1));
        var expenses = Shown(Of("Indirect Expenses", 1));
        return new ProfitAndLossDto(from, to, income, costs, gross, other, expenses, gross + other.Sum(g => g.Amount) - expenses.Sum(g => g.Amount), Notes(before, after));
    }

    public async Task<BalanceSheetDto> BalanceSheetAsync(DateOnly date, CancellationToken ct)
    {
        var yearStart = new DateOnly(FinancialYear.StartYear(date), 4, 1);
        var accounts = await GeneralLedgerService.LoadAsync(db, tenant.OrganizationId, yearStart, date, ct);
        var stock = await StockValues.LoadAsync(db, ct);
        StockValue before = stock(yearStart.AddDays(-1)), now = stock(date);

        var earlier = -accounts.Single(a => a.Ledger.Key == GeneralLedgerService.ProfitAndLossKey).Closing + before.Earned;
        var thisYear = -accounts.Where(a => LedgerGroups.Nominal.Contains(a.Ledger.Group)).Sum(a => a.Closing) + now.Earned - before.Earned;

        // What is owed is a liability and what is owned an asset, whichever group it is in: a customer's advance is owed to them.
        IEnumerable<StatementLineDto> Of(string group, int sign, Func<decimal, bool>? which = null) => accounts
            .Where(a => a.Ledger.Group == group && a.Ledger.Key != GeneralLedgerService.ProfitAndLossKey && (which is null || which(a.Closing)))
            .Select(a => new StatementLineDto(a.Ledger.Key, a.Ledger.Name, sign * a.Closing));
        static bool Debit(decimal v) => v > 0;
        static bool Credit(decimal v) => v < 0;
        decimal Net(string group) => accounts.Where(a => a.Ledger.Group == group).Sum(a => a.Closing);
        StatementGroupDto[] BySign(string group, bool asset) => Net(group) > 0 == asset ? [Group(group, Of(group, asset ? 1 : -1))] : [];

        var liabilities = Shown([
            Group("Capital Account", [.. Of("Capital Account", -1), new(null, "Stock put in without a purchase", now.PutIn)]),
            Group("Reserves & Surplus", Of("Reserves & Surplus", -1)),
            Group("Profit & Loss A/c", [new(null, "Earlier financial years", earlier), new(ProfitThisYearKey, "This financial year", thisYear)]),
            Group("Loans (Liability)", Of("Loans (Liability)", -1)),
            Group("Bank overdrafts", Of("Bank Accounts", -1, Credit)),
            Group("Sundry Creditors", Of("Sundry Creditors", -1, Credit)),
            Group("Advances from customers", Of("Sundry Debtors", -1, Credit)),
            Group("Current Liabilities", [.. Of("Current Liabilities", -1), new(null, "Goods received, not billed yet", now.ReceivedNotBilled)]),
            .. BySign("Duties & Taxes", false),
            Group("Provisions", Of("Provisions", -1)),
            .. BySign("Suspense A/c", false)]);
        var assets = Shown([
            Group("Fixed Assets", Of("Fixed Assets", 1)),
            Group("Investments", Of("Investments", 1)),
            Group("Closing stock", StockLines(now, 1)),
            Group("Sundry Debtors", Of("Sundry Debtors", 1, Debit)),
            Group("Advances to vendors", Of("Sundry Creditors", 1, Debit)),
            Group("Bank Accounts", Of("Bank Accounts", 1, Debit)),
            Group("Cash-in-Hand", Of("Cash-in-Hand", 1)),
            Group("Deposits (Asset)", Of("Deposits (Asset)", 1)),
            Group("Loans & Advances (Asset)", Of("Loans & Advances (Asset)", 1)),
            Group("Current Assets", Of("Current Assets", 1)),
            .. BySign("Duties & Taxes", true),
            .. BySign("Suspense A/c", true)]);
        var notes = Notes(before, now);
        if (Net("Suspense A/c") != 0)
            notes.Add("Suspense A/c is the other side of the bank accounts’ opening balances. Clear it with a journal voucher that says where the money came from, e.g. the owner’s capital.");
        return new BalanceSheetDto(date, liabilities, assets, liabilities.Sum(g => g.Amount), assets.Sum(g => g.Amount), notes);
    }

    private static List<string> Notes(StockValue before, StockValue after)
    {
        var notes = new List<string>();
        if (after.PutIn != before.PutIn)
            notes.Add("Opening stock, stock receipts and upward corrections were not bought here, so they count as brought in by the owner and not as profit.");
        if (after.OrdersOut != before.OrdersOut)
            notes.Add($"Goods worth ₹{(after.OrdersOut - before.OrdersOut).ToString("N2", India)} went out on Sales Orders. They are a cost here without a sale: only sales invoices book one.");
        return notes;
    }

    private static List<StatementLineDto> StockLines(StockValue v, int sign) =>
    [
        new(null, "In the stores", sign * v.Stores), new(null, "Sent on delivery challans, not invoiced", sign * v.Dispatched),
        new(null, "Material at subcontractors", sign * v.Processing), new(null, "Billed, not in a store yet", sign * v.BilledNotStored),
    ];

    private static StatementGroupDto Group(string name, IEnumerable<StatementLineDto> lines)
    {
        var shown = lines.Where(l => l.Amount != 0).OrderBy(l => l.Key is null).ThenBy(l => l.Key is null ? "" : l.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return new(name, shown.Sum(l => l.Amount), shown);
    }

    private static List<StatementGroupDto> Shown(params StatementGroupDto[] groups) => groups.Where(g => g.Lines.Count > 0).ToList();
}
