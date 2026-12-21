using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface IGeneralLedgerService
{
    Task<TrialBalanceDto> TrialBalanceAsync(DateOnly from, DateOnly to, CancellationToken ct);
    /// <param name="key">A ledger's key from the trial balance.</param>
    Task<LedgerStatementDto> StatementAsync(string key, DateOnly from, DateOnly to, CancellationToken ct);
}

/// <summary>
/// Accounts › General Ledger: the trial balance and each ledger's entries, read from <see cref="AccountingBooks"/> every time.
/// Income and expenses start each financial year at nothing; the years before are in <see cref="ProfitAndLoss"/>.
/// </summary>
public sealed class GeneralLedgerService(ErpDbContext db, ITenantContext tenant) : IGeneralLedgerService
{
    public const string ProfitAndLoss = "Profit & Loss A/c";
    private const string OpeningType = "Opening balance";
    internal const string ProfitAndLossKey = "profit-and-loss";

    /// <param name="Amount">Debit positive.</param>
    internal sealed record Entry(TallyVoucher Voucher, decimal Amount);
    internal sealed record Account(TallyLedger Ledger, decimal Opening, List<Entry> Entries)
    {
        public decimal Debit => Entries.Sum(e => Math.Max(e.Amount, 0));
        public decimal Credit => Entries.Sum(e => Math.Max(-e.Amount, 0));
        public decimal Closing => Opening + Entries.Sum(e => e.Amount);
    }

    public async Task<TrialBalanceDto> TrialBalanceAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var rows = (await LoadAsync(db, tenant.OrganizationId, from, to, ct)).Where(a => a.Opening != 0 || a.Entries.Count > 0)
            .OrderBy(a => Array.IndexOf(LedgerGroups.All, a.Ledger.Group)).ThenBy(a => a.Ledger.Name, StringComparer.OrdinalIgnoreCase)
            .Select(a => new TrialBalanceRowDto(a.Ledger.Key, a.Ledger.Name, a.Ledger.Group, a.Opening, a.Debit, a.Credit, a.Closing)).ToList();
        return new TrialBalanceDto(from, to, rows, rows.Sum(r => Math.Max(r.Opening, 0)), rows.Sum(r => Math.Max(-r.Opening, 0)),
            rows.Sum(r => r.Debit), rows.Sum(r => r.Credit), rows.Sum(r => Math.Max(r.Closing, 0)), rows.Sum(r => Math.Max(-r.Closing, 0)));
    }

    public async Task<LedgerStatementDto> StatementAsync(string key, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var a = (await LoadAsync(db, tenant.OrganizationId, from, to, ct)).FirstOrDefault(x => x.Ledger.Key == key) ?? throw new NotFoundException("There is no such ledger.");
        var balance = a.Opening;
        var rows = a.Entries.Select(e =>
        {
            balance += e.Amount;
            var v = e.Voucher;
            return new LedgerRowDto(v.Id, v.Date, v.Type, v.Number, v.Route, Against(v, a.Ledger.Name), v.Reference ?? v.Remark, Math.Max(e.Amount, 0), Math.Max(-e.Amount, 0), balance);
        }).ToList();
        return new LedgerStatementDto(key, a.Ledger.Name, a.Ledger.Group, from, to, a.Opening, a.Debit, a.Credit, a.Closing, rows);
    }

    /// <summary>The other side: the customer, vendor or account the document is about, or on that one's own ledger what the most went to.</summary>
    private static string Against(TallyVoucher v, string ledger)
    {
        if (v.Type == AccountingBooks.Journal)   // no party: the largest on the other side
        {
            var side = Math.Sign(v.Entries.First(e => e.Ledger == ledger).Amount);
            return v.Entries.Where(e => Math.Sign(e.Amount) != side).MaxBy(e => Math.Abs(e.Amount))!.Ledger;
        }
        return v.Party != ledger ? v.Party : v.Entries.Where(e => e.Ledger != ledger).OrderByDescending(e => Math.Abs(e.Amount)).Select(e => e.Ledger).FirstOrDefault() ?? "";
    }

    /// <summary>Every ledger with its balance before <paramref name="from"/> and its entries since; also the base of <see cref="FinancialStatementService"/>.</summary>
    internal static async Task<List<Account>> LoadAsync(ErpDbContext db, Guid organizationId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (to < from) throw new DomainException("The last date can't be before the first.");
        if (FinancialYear.StartYear(from) != FinancialYear.StartYear(to))
            throw new DomainException("Choose dates inside one financial year (April to March): income and expenses start again each year.");
        var yearStart = new DateOnly(FinancialYear.StartYear(from), 4, 1);

        var companyState = await db.Organizations.AsNoTracking().Where(o => o.Id == organizationId).Select(o => o.State).SingleAsync(ct);
        // From the very first document: a balance is everything before it.
        var books = await AccountingBooks.LoadAsync(db, companyState, DateOnly.MinValue, to, ct);
        var names = books.Ledgers.ToDictionary(l => l.Key, l => l.Name);
        var openings = (await db.BankAccounts.AsNoTracking().Where(a => a.OpeningBalance != 0 && a.OpeningDate <= to).OrderBy(a => a.CreatedAt).ToListAsync(ct))
            .Select(a => new TallyVoucher(OpeningType, a.Id, "", a.OpeningDate, names[AccountingBooks.BankKey(a.Id)], null, null, "/accounts/bank-accounts", Math.Abs(a.OpeningBalance),
                [new(names[AccountingBooks.BankKey(a.Id)], -a.OpeningBalance), new(AccountingBooks.OpeningDifference, a.OpeningBalance)]));

        var ledgers = books.Ledgers.Append(new TallyLedger(ProfitAndLoss, "Capital Account") { Key = ProfitAndLossKey }).ToList();
        var nominal = ledgers.Where(l => LedgerGroups.Nominal.Contains(l.Group)).Select(l => l.Name).ToHashSet();
        var opening = ledgers.ToDictionary(l => l.Name, _ => 0m);
        var entries = ledgers.ToDictionary(l => l.Name, _ => new List<Entry>());
        foreach (var v in openings.Concat(books.Vouchers).OrderBy(v => v.Date))   // a stable sort: the opening balance stays first on its day
        {
            // An account that opens on the first day of the period opens with its balance, as on its own statement.
            var before = v.Date < from || (v.Type == OpeningType && v.Date == from);
            foreach (var g in v.Entries.GroupBy(e => e.Ledger))
            {
                var amount = -g.Sum(e => e.Amount);   // the books' sign is Tally's: credit positive
                if (amount == 0) continue;
                if (!before) entries[g.Key].Add(new Entry(v, amount));
                else opening[v.Date < yearStart && nominal.Contains(g.Key) ? ProfitAndLoss : g.Key] += amount;
            }
        }
        return ledgers.Select(l => new Account(l, opening[l.Name], entries[l.Name])).ToList();
    }
}
