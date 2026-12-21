using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface IBankingService
{
    Task<IReadOnlyList<BankAccountDto>> AccountsAsync(CancellationToken ct);
    Task<IReadOnlyList<BankAccountLookupDto>> AccountLookupAsync(CancellationToken ct);
    Task<BankAccountDto> SaveAccountAsync(Guid? id, UpsertBankAccountRequest req, CancellationToken ct);
    Task DeleteAccountAsync(Guid id, CancellationToken ct);

    /// <param name="kind">Receipt or Payment (<see cref="BankTransactionKind"/>), like everywhere below.</param>
    Task<PagedResult<MoneySummaryDto>> ListAsync(string kind, string? status, Guid? partyId, bool advances, string? search, int page, int pageSize, CancellationToken ct);
    Task<MoneyDto> GetAsync(string kind, Guid id, CancellationToken ct);
    Task<IReadOnlyList<OpenItemDto>> OpenItemsAsync(string kind, Guid? partyId, CancellationToken ct);
    Task<SettlementDto> SettlementAsync(string kind, string documentKind, Guid documentId, CancellationToken ct);
    Task<MoneyDto> RecordAsync(string kind, RecordMoneyRequest req, CancellationToken ct);
    /// <summary>Replaces what the receipt / payment is set against: adjusts an advance, or corrects a wrong allocation.</summary>
    Task<MoneyDto> AllocateAsync(string kind, Guid id, AllocateRequest req, CancellationToken ct);
    Task CancelAsync(string kind, Guid id, CancellationToken ct);

    Task<BankStatementDto> StatementAsync(Guid accountId, DateOnly from, DateOnly to, CancellationToken ct);
    Task<Guid> TransferAsync(TransferRequest req, CancellationToken ct);
    Task ClearAsync(Guid id, ClearRequest req, CancellationToken ct);
}

/// <summary>
/// Bank accounts, receipts, payments, transfers and the statement (ROADMAP.md Phase 6). It keeps books: no money is moved.
/// Lock order: the transaction, then the documents it settles (by kind, then id). The plan is checked by the controllers.
/// </summary>
public sealed class BankingService(ErpDbContext db, IStockPosting posting, ITenantContext tenant, TimeProvider clock) : IBankingService
{
    private const int MaxOpenItems = 500;
    private DateOnly Today => clock.BusinessDate();
    private static string Prefix(string kind) => kind switch { BankTransactionKind.Receipt => "RCT", BankTransactionKind.Payment => "PMT", _ => "TRF" };
    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    // ---------------------------------------------------------------- Accounts
    private IQueryable<BankTransaction> Live => db.BankTransactions.AsNoTracking().Where(t => t.Status == DocStatus.Submitted);

    public async Task<IReadOnlyList<BankAccountDto>> AccountsAsync(CancellationToken ct)
    {
        var accounts = await db.BankAccounts.AsNoTracking().OrderBy(a => a.AccountType).ThenBy(a => a.Name).ToListAsync(ct);
        var from = await Live.GroupBy(t => new { t.BankAccountId, t.Kind }).Select(g => new
        {
            g.Key.BankAccountId, g.Key.Kind, Book = g.Sum(t => t.Amount), Cleared = g.Sum(t => t.ClearedOn != null ? t.Amount : 0),
        }).ToListAsync(ct);
        var into = await Live.Where(t => t.ToAccountId != null).GroupBy(t => t.ToAccountId!.Value)
            .Select(g => new { g.Key, Book = g.Sum(t => t.Amount), Cleared = g.Sum(t => t.ToClearedOn != null ? t.Amount : 0) }).ToDictionaryAsync(x => x.Key, ct);
        return accounts.Select(a =>
        {
            var (book, cleared) = (a.OpeningBalance, a.OpeningBalance);
            foreach (var m in from.Where(m => m.BankAccountId == a.Id))
            {
                var sign = m.Kind == BankTransactionKind.Receipt ? 1 : -1;
                (book, cleared) = (book + sign * m.Book, cleared + sign * m.Cleared);
            }
            if (into.TryGetValue(a.Id, out var i)) (book, cleared) = (book + i.Book, cleared + i.Cleared);
            return new BankAccountDto(a.Id, a.Name, a.AccountType, a.BankName, a.AccountNo, a.Ifsc, a.OpeningBalance, a.OpeningDate, a.IsActive, book, cleared);
        }).ToList();
    }

    public async Task<IReadOnlyList<BankAccountLookupDto>> AccountLookupAsync(CancellationToken ct) =>
        // Banks before cash boxes: the screens start on the first one.
        await db.BankAccounts.AsNoTracking().OrderBy(a => a.AccountType).ThenBy(a => a.Name)
            .Select(a => new BankAccountLookupDto(a.Id, a.Name, a.AccountType, a.OpeningDate, a.IsActive)).ToListAsync(ct);

    public async Task<BankAccountDto> SaveAccountAsync(Guid? id, UpsertBankAccountRequest req, CancellationToken ct)
    {
        if (!BankAccountType.All.Contains(req.AccountType)) throw new DomainException("The type must be Bank or Cash.");
        if (req.OpeningDate > Today) throw new DomainException("The opening date can't be in the future.");
        var a = id is null ? new BankAccount { Id = Guid.NewGuid() }
            : await db.BankAccounts.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Bank account not found.");
        var name = req.Name.Trim();
        if (await db.BankAccounts.AnyAsync(x => x.Name.ToLower() == name.ToLower() && x.Id != a.Id, ct))
            throw new ConflictException($"There is already an account named {name}.");
        if (id is not null && req.OpeningDate > a.OpeningDate &&
            await Live.AnyAsync(t => (t.BankAccountId == id || t.ToAccountId == id) && t.Date < req.OpeningDate, ct))
            throw new DomainException("There are transactions before that opening date.");
        var bank = req.AccountType == BankAccountType.Bank;
        (a.Name, a.AccountType, a.IsActive) = (name, req.AccountType, req.IsActive);
        (a.BankName, a.AccountNo, a.Ifsc) = bank ? (Clean(req.BankName), Clean(req.AccountNo), Clean(req.Ifsc)?.ToUpperInvariant()) : (null, null, null);
        (a.OpeningBalance, a.OpeningDate) = (Money.R2(req.OpeningBalance), req.OpeningDate);
        if (id is null) db.BankAccounts.Add(a);
        await db.SaveChangesAsync(ct);
        return (await AccountsAsync(ct)).Single(x => x.Id == a.Id);
    }

    public async Task DeleteAccountAsync(Guid id, CancellationToken ct)
    {
        if (await db.BankTransactions.AnyAsync(t => t.BankAccountId == id || t.ToAccountId == id, ct))
            throw new ConflictException("This account has transactions and can't be deleted; make it inactive instead.");
        if (await db.BankAccounts.Where(a => a.Id == id).ExecuteDeleteAsync(ct) == 0) throw new NotFoundException("Bank account not found.");
    }

    private async Task<BankAccount> UsableAccountAsync(Guid id, DateOnly date, CancellationToken ct)
    {
        var a = await db.BankAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Bank account not found.");
        if (!a.IsActive) throw new DomainException($"{a.Name} is inactive.");
        if (date < a.OpeningDate) throw new DomainException($"{a.Name} starts on {a.OpeningDate:dd MMM yyyy}; nothing can be recorded before that.");
        return a;
    }

    // ---------------------------------------------------------------- Receipts and payments
    public async Task<PagedResult<MoneySummaryDto>> ListAsync(string kind, string? status, Guid? partyId, bool advances, string? search, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.BankTransactions.AsNoTracking().Where(t => t.Kind == kind);
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(t => t.Status == status);
        if (partyId is { } pid) q = q.Where(t => t.CustomerId == pid || t.VendorId == pid);
        if (advances) q = q.Where(t => t.Status == DocStatus.Submitted && t.Head == null && t.Amount > t.Allocations.Sum(a => a.Amount));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = $"%{search.Trim()}%";
            q = q.Where(t => EF.Functions.ILike(t.Number, s) || EF.Functions.ILike(t.Reference ?? "", s) || EF.Functions.ILike(t.Head ?? "", s)
                || EF.Functions.ILike(t.PartyName ?? "", s) || EF.Functions.ILike(t.Customer!.Name ?? "", s) || EF.Functions.ILike(t.Vendor!.Name ?? "", s));
        }
        var total = await q.LongCountAsync(ct);
        var items = await q.OrderByDescending(t => t.Date).ThenByDescending(t => t.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(t => new MoneySummaryDto(t.Id, t.Number, t.Kind, t.Date, t.BankAccount!.Name,
                t.Customer != null ? t.Customer.Name : t.Vendor != null ? t.Vendor.Name : t.PartyName, t.Head, t.Mode, t.Reference, t.Amount,
                t.Head != null || t.Status != DocStatus.Submitted ? 0 : t.Amount - t.Allocations.Sum(a => a.Amount), t.Status))
            .ToListAsync(ct);
        return new PagedResult<MoneySummaryDto>(items, page, pageSize, total);
    }

    public async Task<MoneyDto> GetAsync(string kind, Guid id, CancellationToken ct)
    {
        var t = await db.BankTransactions.AsNoTracking().Include(x => x.BankAccount).Include(x => x.Customer).Include(x => x.Vendor).Include(x => x.Allocations)
            .FirstOrDefaultAsync(x => x.Id == id && x.Kind == kind, ct) ?? throw new NotFoundException($"{kind} not found.");
        var documents = new Dictionary<Guid, Settlements.Row>();
        foreach (var g in t.Allocations.Select(a => a.Document()).GroupBy(d => d.Kind))
        {
            var ids = g.Select(d => d.Id).ToList();
            foreach (var r in await db.Rows(g.Key).Where(r => ids.Contains(r.DocumentId)).ToListAsync(ct)) documents[r.DocumentId] = r;
        }
        var createdBy = await db.Users.AsNoTracking().Where(u => u.Id == t.CreatedByUserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        var unallocated = t.Head is null && t.Status == DocStatus.Submitted ? t.Amount - t.Allocations.Sum(a => a.Amount) : 0;
        return new MoneyDto(t.Id, t.Number, t.Kind, t.Date, t.BankAccountId, t.BankAccount!.Name, t.CustomerId ?? t.VendorId,
            t.Customer?.Name ?? t.Vendor?.Name ?? t.PartyName, t.Head, t.Mode, t.Reference, t.Amount, unallocated, t.Remarks, t.Status, t.ClearedOn,
            AmountInWords.Rupees(t.Amount), createdBy, t.CreatedAt, t.CancelledAt,
            t.Allocations.Select(a => (Row: documents[a.Document().Id], a)).OrderBy(x => x.Row.Date).ThenBy(x => x.Row.Number)
                .Select(x => new AllocationDto(x.Row.Kind, x.Row.DocumentId, x.Row.Number, x.Row.Date, x.Row.Total, x.a.Amount, x.a.Deduction)).ToList());
    }

    public async Task<IReadOnlyList<OpenItemDto>> OpenItemsAsync(string kind, Guid? partyId, CancellationToken ct)
    {
        var rows = new List<Settlements.Row>();
        foreach (var k in SettlementKind.For(kind))
            rows.AddRange(await db.Rows(k).Where(Settlements.StillOpen).Where(r => partyId == null || r.PartyId == partyId)
                .OrderBy(r => r.DueDate).ThenBy(r => r.Number).Take(MaxOpenItems).ToListAsync(ct));
        return rows.OrderBy(r => r.DueDate ?? r.Date).ThenBy(r => r.Number).Select(r => r.ToDto()).ToList();
    }

    public async Task<SettlementDto> SettlementAsync(string kind, string documentKind, Guid documentId, CancellationToken ct)
    {
        if (!SettlementKind.For(kind).Contains(documentKind)) throw new NotFoundException("Document not found.");
        var r = await db.Rows(documentKind).FirstOrDefaultAsync(x => x.DocumentId == documentId, ct) ?? throw new NotFoundException("Document not found.");
        var entries = await db.BankAllocations.AsNoTracking().Of(documentKind, documentId).Where(a => a.BankTransaction!.Status == DocStatus.Submitted)
            .OrderBy(a => a.BankTransaction!.Date).ThenBy(a => a.BankTransaction!.Number)
            .Select(a => new SettlementEntryDto(a.BankTransactionId, a.BankTransaction!.Number, a.BankTransaction.Date, a.Amount, a.Deduction)).ToListAsync(ct);
        return new SettlementDto(r.Total, r.Noted, r.Settled, r.Outstanding, entries);
    }

    public async Task<MoneyDto> RecordAsync(string kind, RecordMoneyRequest req, CancellationToken ct)
    {
        var receipt = kind == BankTransactionKind.Receipt;
        var date = req.Date ?? Today;
        if (date > Today) throw new DomainException("The date can't be in the future.");
        if (!PaymentMode.All.Contains(req.Mode)) throw new DomainException($"The mode must be one of {string.Join(", ", PaymentMode.All)}.");
        var (head, allocations) = (Clean(req.Head), req.Allocations ?? []);
        if (req.PartyId is null == head is null)
            throw new DomainException(receipt ? "Choose the customer, or say what the income is for." : "Choose the vendor, or say what the expense is for.");
        if (head is not null && allocations.Count > 0) throw new DomainException(receipt ? "Other income can't be set against invoices." : "A direct expense can't be set against bills.");
        if (req.PartyId is { } party && !(receipt ? await db.Customers.AnyAsync(c => c.Id == party, ct) : await db.Vendors.AnyAsync(v => v.Id == party, ct)))
            throw new NotFoundException(receipt ? "Customer not found." : "Vendor not found.");
        await UsableAccountAsync(req.AccountId, date, ct);

        var id = await db.InTransactionAsync(async () =>
        {
            var t = new BankTransaction
            {
                Id = Guid.NewGuid(), Kind = kind, Date = date, BankAccountId = req.AccountId, CustomerId = receipt ? req.PartyId : null,
                VendorId = receipt ? null : req.PartyId, Head = head, PartyName = head is null ? null : Clean(req.PartyName), Mode = req.Mode,
                Reference = Clean(req.Reference), Amount = Money.R2(req.Amount), Remarks = Clean(req.Remarks), CreatedByUserId = tenant.UserId,
            };
            var rows = await AllocationsAsync(t, allocations, ct);
            t.Number = await posting.NextFyNumberAsync(Prefix(kind), date, ct);
            db.BankTransactions.Add(t);
            db.BankAllocations.AddRange(rows);
            await db.SaveChangesAsync(ct);
            return t.Id;
        }, ct);
        return await GetAsync(kind, id, ct);
    }

    public async Task<MoneyDto> AllocateAsync(string kind, Guid id, AllocateRequest req, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var t = await LockAsync(kind, id, ct);
            if (t.Head is not null) throw new DomainException("Only money from a customer or to a vendor can be set against documents.");
            var rows = await AllocationsAsync(t, req.Allocations, ct);
            await db.BankAllocations.Where(a => a.BankTransactionId == id).ExecuteDeleteAsync(ct);
            db.BankAllocations.AddRange(rows);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(kind, id, ct);
    }

    public async Task CancelAsync(string kind, Guid id, CancellationToken ct) =>
        await db.InTransactionAsync(async () =>
        {
            var t = await LockAsync(kind, id, ct);
            if (t.ClearedOn is not null || t.ToClearedOn is not null)
                throw new DomainException($"{t.Number} is ticked off against the bank statement; take the tick off first (Accounts › Bank Transactions).");
            t.Status = DocStatus.Cancelled;
            t.CancelledAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    /// <summary>The live transaction of that kind, locked.</summary>
    private async Task<BankTransaction> LockAsync(string? kind, Guid id, CancellationToken ct)
    {
        var t = await db.LockAsync<BankTransaction>("bank_transactions", id, $"{kind ?? "Transaction"} not found.", ct);
        if (kind is not null && t.Kind != kind) throw new NotFoundException($"{kind} not found.");
        if (t.Status != DocStatus.Submitted) throw new DomainException($"{t.Number} is cancelled.");
        return t;
    }

    /// <summary>Locks the documents and checks them as they are now; returns the new rows (not added yet).</summary>
    private async Task<List<BankAllocation>> AllocationsAsync(BankTransaction t, IReadOnlyList<AllocationRequest> requested, CancellationToken ct)
    {
        var wanted = requested.Select(a => a with { Amount = Money.R2(a.Amount), Deduction = Money.R2(a.Deduction) })
            .Where(a => a.Amount + a.Deduction > 0).OrderBy(a => a.Kind, StringComparer.Ordinal).ThenBy(a => a.DocumentId).ToList();
        if (wanted.GroupBy(a => (a.Kind, a.DocumentId)).Any(g => g.Count() > 1)) throw new DomainException("Each document can appear only once.");
        if (wanted.Any(a => a.Amount < 0 || a.Deduction < 0)) throw new DomainException("Amounts can't be negative.");
        if (wanted.Sum(a => a.Amount) > t.Amount)
            throw new DomainException($"{wanted.Sum(a => a.Amount):0.00} is set against documents, but the {t.Kind.ToLowerInvariant()} is only {t.Amount:0.00}.");

        var rows = new List<BankAllocation>();
        foreach (var a in wanted)
        {
            if (!SettlementKind.For(t.Kind).Contains(a.Kind)) throw new DomainException($"A {t.Kind.ToLowerInvariant()} can't be set against that kind of document.");
            const string missing = "Document not found.";
            _ = a.Kind switch
            {
                SettlementKind.SalesInvoice => (object)await db.LockAsync<SalesInvoice>("sales_invoices", a.DocumentId, missing, ct),
                SettlementKind.LabourInvoice => await db.LockAsync<LabourInvoice>("labour_invoices", a.DocumentId, missing, ct),
                SettlementKind.PurchaseBill => await db.LockAsync<PurchaseBill>("purchase_bills", a.DocumentId, missing, ct),
                _ => await db.LockAsync<ExpenseBill>("expense_bills", a.DocumentId, missing, ct),
            };
            var d = await db.Rows(a.Kind, t.Id).SingleAsync(r => r.DocumentId == a.DocumentId, ct);
            if (d.PartyId != (t.CustomerId ?? t.VendorId)) throw new DomainException($"{d.Number} belongs to {d.Party}.");
            if (d.Status != DocStatus.Submitted) throw new DomainException($"{d.Number} is {d.Status.ToLowerInvariant()}.");
            if (a.Amount + a.Deduction > d.Outstanding)
                throw new DomainException($"Only {Math.Max(0, d.Outstanding):0.00} of {d.Number} is still open.");
            rows.Add(new BankAllocation
            {
                BankTransactionId = t.Id, Amount = a.Amount, Deduction = a.Deduction,
                SalesInvoiceId = a.Kind == SettlementKind.SalesInvoice ? a.DocumentId : null,
                LabourInvoiceId = a.Kind == SettlementKind.LabourInvoice ? a.DocumentId : null,
                PurchaseBillId = a.Kind == SettlementKind.PurchaseBill ? a.DocumentId : null,
                ExpenseBillId = a.Kind == SettlementKind.ExpenseBill ? a.DocumentId : null,
            });
        }
        return rows;
    }

    // ---------------------------------------------------------------- Statement
    public async Task<BankStatementDto> StatementAsync(Guid accountId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (to < from) throw new DomainException("The end date is before the start date.");
        if (to.DayNumber - from.DayNumber > 366) throw new DomainException("Choose a period of at most a year.");
        var account = (await AccountsAsync(ct)).FirstOrDefault(a => a.Id == accountId) ?? throw new NotFoundException("Bank account not found.");
        var mine = Live.Where(t => t.BankAccountId == accountId || t.ToAccountId == accountId);
        var before = await mine.Where(t => t.Date < from)
            .SumAsync(t => t.ToAccountId == accountId || t.Kind == BankTransactionKind.Receipt ? t.Amount : -t.Amount, ct);
        var notCleared = await mine.CountAsync(t => t.ToAccountId == accountId ? t.ToClearedOn == null : t.ClearedOn == null, ct);
        var transactions = await mine.Where(t => t.Date >= from && t.Date <= to).OrderBy(t => t.Date).ThenBy(t => t.CreatedAt).ThenBy(t => t.Number)
            .Select(t => new
            {
                t.Id, t.Number, t.Kind, t.Date, t.Mode, t.Reference, t.Amount, t.Head, t.PartyName, Incoming = t.ToAccountId == accountId,
                Party = t.Customer != null ? t.Customer.Name : t.Vendor != null ? t.Vendor.Name : null,
                From = t.BankAccount!.Name, To = t.ToAccount != null ? t.ToAccount.Name : null, t.ClearedOn, t.ToClearedOn,
            }).ToListAsync(ct);

        var opening = account.OpeningBalance + before;
        var balance = opening;
        var rows = transactions.Select(t =>
        {
            var isIn = t.Incoming || t.Kind == BankTransactionKind.Receipt;
            balance += isIn ? t.Amount : -t.Amount;
            var details = t.Kind == BankTransactionKind.Transfer ? t.Incoming ? $"From {t.From}" : $"To {t.To}"
                : t.Party ?? (t.PartyName is null ? t.Head! : $"{t.Head} · {t.PartyName}");
            return new StatementRowDto(t.Id, t.Number, t.Kind, t.Date, details, t.Mode, t.Reference, isIn ? t.Amount : 0, isIn ? 0 : t.Amount, balance,
                t.Incoming ? t.ToClearedOn : t.ClearedOn);
        }).ToList();
        return new BankStatementDto(account.Id, account.Name, from, to, opening, rows.Sum(r => r.MoneyIn), rows.Sum(r => r.MoneyOut), balance,
            account.Balance, account.ClearedBalance, notCleared, rows);
    }

    public async Task<Guid> TransferAsync(TransferRequest req, CancellationToken ct)
    {
        var date = req.Date ?? Today;
        if (date > Today) throw new DomainException("The date can't be in the future.");
        if (req.FromAccountId == req.ToAccountId) throw new DomainException("Choose two different accounts.");
        if (!PaymentMode.All.Contains(req.Mode)) throw new DomainException($"The mode must be one of {string.Join(", ", PaymentMode.All)}.");
        await UsableAccountAsync(req.FromAccountId, date, ct);
        await UsableAccountAsync(req.ToAccountId, date, ct);
        return await db.InTransactionAsync(async () =>
        {
            var t = new BankTransaction
            {
                Id = Guid.NewGuid(), Number = await posting.NextFyNumberAsync(Prefix(BankTransactionKind.Transfer), date, ct), Kind = BankTransactionKind.Transfer,
                Date = date, BankAccountId = req.FromAccountId, ToAccountId = req.ToAccountId, Mode = req.Mode, Reference = Clean(req.Reference),
                Amount = Money.R2(req.Amount), Remarks = Clean(req.Remarks), CreatedByUserId = tenant.UserId,
            };
            db.BankTransactions.Add(t);
            await db.SaveChangesAsync(ct);
            return t.Id;
        }, ct);
    }

    public async Task ClearAsync(Guid id, ClearRequest req, CancellationToken ct) =>
        await db.InTransactionAsync(async () =>
        {
            var t = await LockAsync(null, id, ct);
            if (t.BankAccountId != req.AccountId && t.ToAccountId != req.AccountId) throw new NotFoundException("Transaction not found in this account.");
            if (req.ClearedOn < t.Date) throw new DomainException($"The bank can't show {t.Number} before its date ({t.Date:dd MMM yyyy}).");
            if (req.ClearedOn > Today) throw new DomainException("The date can't be in the future.");
            if (t.ToAccountId == req.AccountId) t.ToClearedOn = req.ClearedOn; else t.ClearedOn = req.ClearedOn;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
}
