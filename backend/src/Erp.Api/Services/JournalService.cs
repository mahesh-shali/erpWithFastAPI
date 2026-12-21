using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface IJournalService
{
    Task<JournalLedgersDto> LedgersAsync(CancellationToken ct);
    Task<JournalLedgerDto> SaveLedgerAsync(Guid? id, UpsertLedgerAccountRequest req, CancellationToken ct);
    Task DeleteLedgerAsync(Guid id, CancellationToken ct);
    Task<PagedResult<JournalVoucherSummaryDto>> ListAsync(string? status, string? search, int page, int pageSize, CancellationToken ct);
    Task<JournalVoucherDto> GetAsync(Guid id, CancellationToken ct);
    Task<JournalVoucherDto> CreateAsync(CreateJournalVoucherRequest req, CancellationToken ct);
    Task<JournalVoucherDto> CancelAsync(Guid id, CancellationToken ct);
}

/// <summary>Accounts › Journal Vouchers, and the ledgers an organization makes for them.</summary>
public sealed class JournalService(ErpDbContext db, IStockPosting posting, ITenantContext tenant, TimeProvider clock) : IJournalService
{
    private static JournalLedgerDto Map(TallyLedger l) =>
        new(l.Key, l.Name, l.Group, l.Key.StartsWith(AccountingBooks.OwnPrefix, StringComparison.Ordinal) ? Guid.Parse(l.Key[AccountingBooks.OwnPrefix.Length..]) : null);
    private static bool IsMoney(TallyLedger l) => l.Key.StartsWith(AccountingBooks.BankPrefix, StringComparison.Ordinal);

    public async Task<JournalLedgersDto> LedgersAsync(CancellationToken ct)
    {
        var chart = await AccountingBooks.ChartAsync(db, ct);
        return new JournalLedgersDto(chart.Ledgers.Where(l => !IsMoney(l)).OrderBy(l => Array.IndexOf(LedgerGroups.All, l.Group))
            .ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase).Select(Map).ToList(), LedgerGroups.ForOwn);
    }

    public async Task<JournalLedgerDto> SaveLedgerAsync(Guid? id, UpsertLedgerAccountRequest req, CancellationToken ct)
    {
        if (!LedgerGroups.ForOwn.Contains(req.Group)) throw new DomainException("Choose a group from the list.");
        var name = TallyNames.Tidy(req.Name);
        if (name.Length < 2) throw new DomainException("Enter a name.");
        var own = await db.LedgerAccounts.ToListAsync(ct);
        if (TallyNames.IsReserved(name) || own.Any(l => l.Id != id && TallyNames.Key(l.Name) == TallyNames.Key(name)))
            throw new DomainException($"There is already a ledger called {name}.");
        var ledger = id is null ? new LedgerAccount { Id = Guid.NewGuid() } : own.SingleOrDefault(l => l.Id == id) ?? throw new NotFoundException("Ledger not found.");
        (ledger.Name, ledger.LedgerGroup) = (name, req.Group);
        if (id is null) db.LedgerAccounts.Add(ledger);
        await db.SaveChangesAsync(ct);
        return Map((await AccountingBooks.ChartAsync(db, ct)).Find(AccountingBooks.OwnKey(ledger.Id))!);
    }

    public async Task DeleteLedgerAsync(Guid id, CancellationToken ct)
    {
        if (await db.JournalLines.AnyAsync(l => l.LedgerAccountId == id, ct))
            throw new ConflictException("Journal vouchers use this ledger (cancelled ones count too), so it can't be deleted.");
        if (await db.LedgerAccounts.Where(l => l.Id == id).ExecuteDeleteAsync(ct) == 0) throw new NotFoundException("Ledger not found.");
    }

    public async Task<PagedResult<JournalVoucherSummaryDto>> ListAsync(string? status, string? search, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.JournalVouchers.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(v => v.Status == status);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = $"%{search.Trim()}%";
            q = q.Where(v => EF.Functions.ILike(v.Number, s) || EF.Functions.ILike(v.Narration, s));
        }
        var total = await q.LongCountAsync(ct);
        var items = await q.OrderByDescending(v => v.Date).ThenByDescending(v => v.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(v => new JournalVoucherSummaryDto(v.Id, v.Number, v.Date, v.Narration, v.Total, v.Status)).ToListAsync(ct);
        return new PagedResult<JournalVoucherSummaryDto>(items, page, pageSize, total);
    }

    public async Task<JournalVoucherDto> GetAsync(Guid id, CancellationToken ct)
    {
        var v = await db.JournalVouchers.AsNoTracking().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new NotFoundException("Journal voucher not found.");
        var chart = await AccountingBooks.ChartAsync(db, ct);
        var createdBy = await db.Users.AsNoTracking().Where(u => u.Id == v.CreatedByUserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        return new JournalVoucherDto(v.Id, v.Number, v.Date, v.Narration, v.Total, v.Status, AmountInWords.Rupees(v.Total), createdBy, v.CreatedAt, v.CancelledAt,
            v.Lines.OrderBy(l => l.LineNo).Select(l =>
            {
                var ledger = chart.Of(l);
                return new JournalLineDto(l.LineNo, ledger.Key, ledger.Name, ledger.Group, l.Debit, l.Credit);
            }).ToList());
    }

    public async Task<JournalVoucherDto> CreateAsync(CreateJournalVoucherRequest req, CancellationToken ct)
    {
        var today = clock.BusinessDate();
        var date = req.Date ?? today;
        if (date > today) throw new DomainException("The date can't be in the future.");
        var chart = await AccountingBooks.ChartAsync(db, ct);
        var lines = req.Lines.Select((l, i) =>
        {
            var ledger = chart.Find(l.Ledger) ?? throw new DomainException($"Line {i + 1}: choose a ledger from the list.");
            if (IsMoney(ledger))
                throw new DomainException($"{ledger.Name}: record money in and out of a bank account or cash box under Receipts, Payments or Bank Transactions, so its statement stays right.");
            var (debit, credit) = (Money.R2(l.Debit), Money.R2(l.Credit));
            if (debit > 0 == credit > 0) throw new DomainException($"Line {i + 1}: enter either a debit or a credit.");
            return (Ledger: ledger, Debit: debit, Credit: credit);
        }).ToList();
        if (lines.GroupBy(l => l.Ledger.Key).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new DomainException($"{twice.First().Ledger.Name} is on more than one line; put it on one.");
        var (total, credits) = (lines.Sum(l => l.Debit), lines.Sum(l => l.Credit));
        if (total != credits) throw new DomainException($"Debits ({total:0.00}) and credits ({credits:0.00}) must be equal.");

        var id = await db.InTransactionAsync(async () =>
        {
            var v = new JournalVoucher
            {
                Id = Guid.NewGuid(), Number = await posting.NextFyNumberAsync("JV", date, ct), Date = date, Narration = req.Narration.Trim(), Total = total,
                CreatedByUserId = tenant.UserId, Lines = lines.Select((l, i) => Line(i + 1, l.Ledger.Key, l.Debit, l.Credit)).ToList(),
            };
            db.JournalVouchers.Add(v);
            await db.SaveChangesAsync(ct);
            return v.Id;
        }, ct);
        return await GetAsync(id, ct);
    }

    private static JournalLine Line(int no, string key, decimal debit, decimal credit)
    {
        Guid? Id(string prefix) => key.StartsWith(prefix, StringComparison.Ordinal) ? Guid.Parse(key[prefix.Length..]) : null;
        var l = new JournalLine
        {
            LineNo = no, Debit = debit, Credit = credit,
            CustomerId = Id(AccountingBooks.CustomerPrefix), VendorId = Id(AccountingBooks.VendorPrefix), LedgerAccountId = Id(AccountingBooks.OwnPrefix),
        };
        if (l.CustomerId is null && l.VendorId is null && l.LedgerAccountId is null) l.AccountKey = key;
        return l;
    }

    public async Task<JournalVoucherDto> CancelAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var v = await db.LockAsync<JournalVoucher>("journal_vouchers", id, "Journal voucher not found.", ct);
            if (v.Status != DocStatus.Submitted) throw new DomainException("This journal voucher is already cancelled.");
            v.Status = DocStatus.Cancelled;
            v.CancelledAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }
}
