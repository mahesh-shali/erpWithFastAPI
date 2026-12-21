using Erp.Api.Data;
using Erp.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

/// <param name="Vouchers">By kind of document, the money last.</param>
/// <param name="Ledgers">Every ledger of the organization, also those without an entry in the period.</param>
public sealed record Books(IReadOnlyList<TallyVoucher> Vouchers, IReadOnlyList<TallyLedger> Ledgers);

/// <summary>The organization's ledgers and which one each customer, vendor, bank account and typed head belongs to.</summary>
public sealed record Chart(IReadOnlyDictionary<Guid, string> Parties, IReadOnlyDictionary<Guid, TallyLedger> Banks,
    IReadOnlyDictionary<(bool Income, string Key), TallyLedger> Heads, IReadOnlyList<TallyLedger> Ledgers)
{
    private readonly Dictionary<string, TallyLedger> _byKey = Ledgers.ToDictionary(l => l.Key);

    /// <summary>Also by the key a head had before the organization made a ledger of that name.</summary>
    public TallyLedger? Find(string key) => _byKey.TryGetValue(key, out var l) ? l
        : Heads.FirstOrDefault(h => AccountingBooks.HeadKey(h.Key.Income, h.Key.Key) == key).Value;

    public TallyLedger Of(JournalLine l) => Find(l.CustomerId is { } c ? AccountingBooks.CustomerKey(c) : l.VendorId is { } v ? AccountingBooks.VendorKey(v)
        : l.LedgerAccountId is { } o ? AccountingBooks.OwnKey(o) : l.AccountKey!) ?? throw new InvalidOperationException($"Journal line {l.Id} is on an unknown ledger.");
}

/// <summary>
/// The issued documents of a period as double entries. Nothing is stored: the General Ledger and the Tally file are both worked
/// out from here, so they can't disagree. Accounts only: the value of the stock is not booked (purchases count as bought).
/// </summary>
public static class AccountingBooks
{
    public const string CustomerPrefix = "customer:", VendorPrefix = "vendor:", BankPrefix = "bank:", OwnPrefix = "ledger:", OpeningDifferenceKey = "opening-difference";
    /// <summary>The other side of the bank accounts' opening balances, until journal vouchers say where they came from.</summary>
    public const string OpeningDifference = "Difference in opening balances";
    public const string Journal = "Journal";
    public static string CustomerKey(Guid id) => CustomerPrefix + id;
    public static string VendorKey(Guid id) => VendorPrefix + id;
    public static string BankKey(Guid id) => BankPrefix + id;
    public static string OwnKey(Guid id) => OwnPrefix + id;
    public static string HeadKey(bool income, string key) => $"{(income ? "income" : "expense")}:{key}";

    /// <summary>Typed heads of receipts and payments are income and expenses, except these: the owner's money and loans.</summary>
    public static string HeadGroup(bool income, string head) => (income, TallyNames.Key(head)) switch
    {
        (true, "CAPITAL INTRODUCED") or (false, "DRAWINGS") => "Capital Account",
        (true, "LOAN RECEIVED") or (false, "LOAN REPAID" or "LOAN REPAYMENT") => "Loans (Liability)",
        (true, _) => "Indirect Incomes",
        _ => "Indirect Expenses",
    };

    /// <summary>The names are given out in a fixed order over everything there is, so they are the same in every period and file.</summary>
    public static async Task<Chart> ChartAsync(ErpDbContext db, CancellationToken ct)
    {
        // One ledger per customer and vendor. Tally knows ledgers by name only, so two parties with one name must be told apart the
        // same way in every file: the names are given out over all parties, not just this period's.
        var customers = await db.Customers.AsNoTracking().OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).Select(c => new { c.Id, c.Name }).ToListAsync(ct);
        var vendors = await db.Vendors.AsNoTracking().OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).Select(c => new { c.Id, c.Name }).ToListAsync(ct);
        var ledgerNames = new TallyNames();
        var names = TallyXml.PartyNames(customers.Select(c => (c.Id, c.Name)).ToList(), vendors.Select(v => (v.Id, v.Name)).ToList(), ledgerNames);
        // Bank accounts, then expenses and other income (typed text: one ledger whatever the capitals and spaces), in the same steady way.
        var accounts = (await db.BankAccounts.AsNoTracking().OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).Select(a => new { a.Id, a.Name, a.AccountType }).ToListAsync(ct))
            .ToDictionary(a => a.Id, a => a.AccountType == BankAccountType.Cash
                ? new TallyLedger(ledgerNames.GiveCash(a.Name), "Cash-in-Hand") { Key = BankKey(a.Id) }
                : new TallyLedger(ledgerNames.Give(a.Name, "Bank"), "Bank Accounts") { Key = BankKey(a.Id) });
        var own = await db.LedgerAccounts.AsNoTracking().OrderBy(l => l.CreatedAt).ThenBy(l => l.Id).ToListAsync(ct);
        var ownLedgers = own.ToDictionary(l => l.Id, l => new TallyLedger(ledgerNames.Give(l.Name, "Ledger"), l.LedgerGroup) { Key = OwnKey(l.Id) });
        var moneyHeads = await db.BankTransactions.AsNoTracking().Where(t => t.Head != null).GroupBy(t => new { t.Kind, t.Head })
            .Select(g => new { g.Key.Kind, Head = g.Key.Head!, At = g.Min(t => t.CreatedAt) }).ToListAsync(ct);
        var billHeads = await db.ExpenseBills.AsNoTracking().GroupBy(b => b.Head).Select(g => new { Head = g.Key, At = g.Min(b => b.CreatedAt) }).ToListAsync(ct);
        var heads = new Dictionary<(bool Income, string Key), TallyLedger>();
        foreach (var h in moneyHeads.Select(h => (Income: h.Kind == BankTransactionKind.Receipt, h.Head, h.At)).Concat(billHeads.Select(h => (Income: false, h.Head, h.At)))
                     .OrderBy(h => h.At).ThenBy(h => h.Income).ThenBy(h => h.Head, StringComparer.Ordinal))
            if (own.FirstOrDefault(l => TallyNames.Key(l.Name) == TallyNames.Key(h.Head)) is { } mine)
                heads[(h.Income, TallyNames.Key(h.Head))] = ownLedgers[mine.Id];
            else if (!heads.ContainsKey((h.Income, TallyNames.Key(h.Head))))
                heads[(h.Income, TallyNames.Key(h.Head))] = new TallyLedger(ledgerNames.Give(h.Head, h.Income ? "Income" : "Expense"),
                    HeadGroup(h.Income, h.Head)) { Key = HeadKey(h.Income, TallyNames.Key(h.Head)) };

        var ledgers = TallyXml.Accounts.Select(a => new TallyLedger(a.Name, a.Group) { Key = $"account:{a.Name}" })
            .Append(new TallyLedger(OpeningDifference, "Suspense A/c") { Key = OpeningDifferenceKey })
            .Concat(accounts.Values).Concat(ownLedgers.Values).Concat(heads.Values.Where(l => !l.Key.StartsWith(OwnPrefix, StringComparison.Ordinal)))
            .Concat(customers.Select(c => new TallyLedger(names[c.Id], "Sundry Debtors", true) { Key = CustomerKey(c.Id) }))
            .Concat(vendors.Select(v => new TallyLedger(names[v.Id], "Sundry Creditors", true) { Key = VendorKey(v.Id) })).ToList();
        return new Chart(names, accounts, heads, ledgers);
    }

    public static async Task<Books> LoadAsync(ErpDbContext db, string? companyState, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var sales = await OutwardSupplies.LoadAsync(db, companyState, from, to, ct);
        var bills = await db.PurchaseBills.AsNoTracking().Include(b => b.Vendor)
            .Where(b => b.Status == DocStatus.Submitted && b.BillDate >= from && b.BillDate <= to).OrderBy(b => b.BillDate).ThenBy(b => b.Number).ToListAsync(ct);
        // A bill books only the accepted goods, so a debit note for rejected ones takes off something that was never owed (as in Settlements).
        var debits = await db.DebitNotes.AsNoTracking().Include(d => d.Vendor)
            .Where(d => d.Status == DocStatus.Submitted && d.Kind != DebitNoteKind.Rejection && d.NoteDate >= from && d.NoteDate <= to).OrderBy(d => d.NoteDate).ThenBy(d => d.Number).ToListAsync(ct);

        var expenses = await db.ExpenseBills.AsNoTracking().Include(b => b.Vendor)
            .Where(b => b.Status == DocStatus.Submitted && b.BillDate >= from && b.BillDate <= to).OrderBy(b => b.BillDate).ThenBy(b => b.Number).ToListAsync(ct);
        var money = await db.BankTransactions.AsNoTracking().Include(t => t.Allocations).Include(t => t.Vendor)
            .Where(t => t.Status == DocStatus.Submitted && t.Date >= from && t.Date <= to).OrderBy(t => t.Date).ThenBy(t => t.Number).ToListAsync(ct);

        var chart = await ChartAsync(db, ct);
        var (names, accounts, heads) = (chart.Parties, chart.Banks, chart.Heads);

        var vouchers = new List<TallyVoucher>();
        foreach (var g in sales.GroupBy(d => (d.Kind, d.Id)))   // a credit note can come in parts
        {
            var d = g.First();
            var sign = d.IsCredit ? -1 : 1;
            var ledger = d.IsExport ? TallyXml.ExportSales : d.Kind == OutwardKind.LabourInvoice ? TallyXml.LabourCharges : TallyXml.Sales;
            var lines = g.SelectMany(x => x.Lines).ToList();
            vouchers.Add(TallyVoucher.Balanced(d.IsCredit ? "Credit Note" : "Sales", d.Id, d.Number, d.Date, names[d.CustomerId], null, null, d.Route,
                -sign * d.DocumentTotal,
                (ledger, sign * lines.Sum(l => l.Taxable)), (TallyXml.OutputIgst, sign * lines.Sum(l => l.Igst)),
                (TallyXml.OutputCgst, sign * lines.Sum(l => l.Cgst)), (TallyXml.OutputSgst, sign * lines.Sum(l => l.Sgst))));
        }
        foreach (var b in bills)
        {
            var t = GstPayloads.Split(b.TaxTotal, SalesInvoiceService.IsInterState(companyState, b.VendorState, b.VendorCountry));
            vouchers.Add(TallyVoucher.Balanced("Purchase", b.Id, b.Number, b.BillDate, names[b.VendorId], b.VendorInvoiceNo, b.VendorInvoiceDate,
                $"/purchase/bills/{b.Id}", b.GrandTotal,
                (TallyXml.Purchases, -b.SubTotal), (TallyXml.Freight, -b.Freight), (TallyXml.Packing, -b.PackingForwarding),
                (TallyXml.Insurance, -b.Insurance), (TallyXml.OtherCharges, -b.OtherCharges), (TallyXml.InputIgst, -t.Igst),
                (TallyXml.InputCgst, -t.Cgst), (TallyXml.InputSgst, -t.Sgst)));
        }
        foreach (var d in debits)
        {
            var t = GstPayloads.Split(d.TaxTotal, SalesInvoiceService.IsInterState(companyState, d.VendorState, d.VendorCountry));
            vouchers.Add(TallyVoucher.Balanced("Debit Note", d.Id, d.Number, d.NoteDate, names[d.VendorId], null, null, $"/purchase/debit-notes/{d.Id}",
                -d.GrandTotal, (TallyXml.Purchases, d.SubTotal), (TallyXml.InputIgst, t.Igst), (TallyXml.InputCgst, t.Cgst), (TallyXml.InputSgst, t.Sgst)));
        }
        foreach (var b in expenses)
        {
            var t = GstPayloads.Split(b.TaxTotal, SalesInvoiceService.IsInterState(companyState, b.VendorState, b.VendorCountry));
            vouchers.Add(TallyVoucher.Balanced("Purchase", b.Id, b.Number, b.BillDate, names[b.VendorId], b.VendorBillNo, b.VendorBillDate,
                $"/accounts/expense-bills/{b.Id}", b.GrandTotal, (heads[(false, TallyNames.Key(b.Head))].Name, -b.SubTotal),
                (TallyXml.InputIgst, -t.Igst), (TallyXml.InputCgst, -t.Cgst), (TallyXml.InputSgst, -t.Sgst)));
        }
        var journals = await db.JournalVouchers.AsNoTracking().Include(v => v.Lines)
            .Where(v => v.Status == DocStatus.Submitted && v.Date >= from && v.Date <= to).OrderBy(v => v.Date).ThenBy(v => v.Number).ToListAsync(ct);
        foreach (var v in journals)
        {
            // Debits first, as a journal is read. A customer's or vendor's amount is a bill of its own: no invoice is settled by it.
            var entries = v.Lines.OrderBy(l => l.Debit == 0).ThenBy(l => l.LineNo).Select(l =>
            {
                var (ledger, amount) = (chart.Of(l), l.Credit - l.Debit);
                return new TallyEntry(ledger.Name, amount, ledger.IsParty ? [new TallyBill(v.Number, "New Ref", amount)] : null);
            }).ToList();
            vouchers.Add(new TallyVoucher(Journal, v.Id, v.Number, v.Date, entries[0].Ledger, null, null, $"/accounts/journal-vouchers/{v.Id}", v.Total, entries,
                $"ERP {v.Number} · {v.Narration}") { Remark = v.Narration });
        }
        // Last, so the bills that money settles are in Tally before it.
        var billNames = await BillNamesAsync(db, money.SelectMany(t => t.Allocations).ToList(), ct);
        foreach (var t in money)
        {
            var bank = accounts[t.BankAccountId].Name;
            var about = string.Join(" · ", new[] { $"ERP {t.Number}", t.Mode, t.Reference, t.PartyName, t.Remarks }.Where(s => !string.IsNullOrWhiteSpace(s)));
            if (t.Kind == BankTransactionKind.Transfer)
            {
                vouchers.Add(TallyVoucher.Money("Contra", t, accounts[t.ToAccountId!.Value].Name, bank, 1, null, null, "/accounts/bank-transactions", about));
                continue;
            }
            var receipt = t.Kind == BankTransactionKind.Receipt;
            var other = t.Head is null ? names[(receipt ? t.CustomerId : t.VendorId)!.Value] : heads[(receipt, TallyNames.Key(t.Head))].Name;
            vouchers.Add(TallyVoucher.Money(t.Kind, t, other, bank, receipt ? -1 : 1, t.Head is null ? a => billNames[a.Id] : null,
                receipt ? TallyXml.CustomerDeductions : TallyXml.VendorDeductions, $"/cash-flow/{(receipt ? "receipts" : "payments")}/{t.Id}", about));
        }
        vouchers.RemoveAll(v => v.Entries.Count == 0);   // a free sample: nothing to book

        return new Books(vouchers, chart.Ledgers);
    }

    /// <summary>The name each settled document's bill has in Tally: our invoice number, the vendor's bill number (as its own voucher gives it).</summary>
    private static async Task<Dictionary<Guid, string>> BillNamesAsync(ErpDbContext db, List<BankAllocation> allocations, CancellationToken ct)
    {
        List<Guid> Ids(Func<BankAllocation, Guid?> pick) => allocations.Select(pick).OfType<Guid>().Distinct().ToList();
        var (sales, labour, purchase, expense) = (Ids(a => a.SalesInvoiceId), Ids(a => a.LabourInvoiceId), Ids(a => a.PurchaseBillId), Ids(a => a.ExpenseBillId));
        var bills = new Dictionary<Guid, string>();
        foreach (var d in await db.SalesInvoices.Where(d => sales.Contains(d.Id)).Select(d => new { d.Id, Name = d.Number }).ToListAsync(ct)) bills[d.Id] = d.Name;
        foreach (var d in await db.LabourInvoices.Where(d => labour.Contains(d.Id)).Select(d => new { d.Id, Name = d.Number }).ToListAsync(ct)) bills[d.Id] = d.Name;
        foreach (var d in await db.PurchaseBills.Where(d => purchase.Contains(d.Id)).Select(d => new { d.Id, Name = d.VendorInvoiceNo }).ToListAsync(ct)) bills[d.Id] = d.Name;
        foreach (var d in await db.ExpenseBills.Where(d => expense.Contains(d.Id)).Select(d => new { d.Id, Name = d.VendorBillNo }).ToListAsync(ct)) bills[d.Id] = d.Name;
        return allocations.ToDictionary(a => a.Id, a => bills[(a.SalesInvoiceId ?? a.LabourInvoiceId ?? a.PurchaseBillId ?? a.ExpenseBillId)!.Value]);
    }
}
