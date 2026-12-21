using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface ITallyService
{
    Task<TallyPreviewDto> PreviewAsync(DateOnly from, DateOnly to, CancellationToken ct);
    /// <param name="kind">"masters" (the ledgers, imported first) or "vouchers".</param>
    Task<ExportFileDto> FileAsync(string kind, DateOnly from, DateOnly to, CancellationToken ct);
}

/// <summary>
/// Reports › Tally Upload: the period's issued sales and labour invoices, credit notes, purchase and expense bills, debit notes,
/// receipts, payments and transfers as accounting vouchers for TallyPrime's Import (masters first, then transactions).
/// Accounts only: stock stays in the ERP.
/// </summary>
public sealed class TallyService(ErpDbContext db, ITenantContext tenant, IBillingService billing) : ITallyService
{
    public const string Masters = "masters";
    public const string Vouchers = "vouchers";

    private sealed record Loaded(IReadOnlyList<TallyVoucher> Vouchers, IReadOnlyList<TallyLedger> Ledgers, List<ExportProblemDto> Problems);

    public async Task<TallyPreviewDto> PreviewAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var x = await LoadAsync(from, to, ct);
        return new TallyPreviewDto(from, to,
            x.Vouchers.GroupBy(v => v.Type).Select(g => new TallyVoucherTypeDto(g.Key, g.Count(), g.Sum(v => v.Total))).ToList(),
            x.Ledgers.Select(l => new TallyLedgerDto(l.Name, l.Group)).ToList(),
            x.Vouchers.Select(v => new TallyVoucherDto(v.Type, v.Id, v.Number, v.Date, v.Party, v.Total, v.Route)).ToList(), x.Problems, x.Vouchers.Count > 0);
    }

    public async Task<ExportFileDto> FileAsync(string kind, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (kind is not (Masters or Vouchers)) throw new DomainException("Choose the ledgers or the vouchers.");
        var x = await LoadAsync(from, to, ct);
        if (x.Vouchers.Count == 0) throw new DomainException("There is nothing to send to Tally in these dates.");
        return new ExportFileDto($"Tally_{kind}_{from:yyyyMMdd}_{to:yyyyMMdd}.xml", "application/xml",
            kind == Masters ? TallyXml.MastersFile(x.Ledgers) : TallyXml.VouchersFile(x.Vouchers));
    }

    private async Task<Loaded> LoadAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        await billing.EnsureAsync(PlanFeature.TallyUpload, ct);
        if (to < from) throw new DomainException("The last date can't be before the first.");
        if (to.DayNumber - from.DayNumber > 366) throw new DomainException("Choose at most one year at a time.");

        var companyState = await db.Organizations.AsNoTracking().Where(o => o.Id == tenant.OrganizationId).Select(o => o.State).SingleAsync(ct);
        var books = await AccountingBooks.LoadAsync(db, companyState, from, to, ct);
        // Tally works out its own difference in opening balances; a voucher that clears ours would upset it.
        var vouchers = books.Vouchers.Where(v => v.Entries.All(e => e.Ledger != AccountingBooks.OpeningDifference)).ToList();

        var used = vouchers.SelectMany(v => v.Entries).Select(e => e.Ledger).ToHashSet();
        // The customers and vendors go with their address and GSTIN.
        var parties = books.Ledgers.Where(l => l.IsParty && used.Contains(l.Name)).ToDictionary(l => l.Key);
        var partyIds = parties.Keys.Select(k => Guid.Parse(k[(k.IndexOf(':') + 1)..])).ToList();
        foreach (var c in await db.Customers.AsNoTracking().Where(c => partyIds.Contains(c.Id)).ToListAsync(ct))
            parties[AccountingBooks.CustomerKey(c.Id)] = new TallyLedger(parties[AccountingBooks.CustomerKey(c.Id)].Name, "Sundry Debtors", true, c.Address, c.City, c.PostalCode, c.State, c.Country, c.TaxId, c.Email);
        foreach (var v in await db.Vendors.AsNoTracking().Where(v => partyIds.Contains(v.Id)).ToListAsync(ct))
            parties[AccountingBooks.VendorKey(v.Id)] = new TallyLedger(parties[AccountingBooks.VendorKey(v.Id)].Name, "Sundry Creditors", true, v.Address, v.City, v.PostalCode, v.State, v.Country, v.TaxId, v.Email);
        var ledgers = books.Ledgers.Where(l => !l.IsParty && used.Contains(l.Name))
            .Concat(parties.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)).ToList();

        var problems = new List<ExportProblemDto>();
        var drafts = await db.SalesInvoices.CountAsync(i => i.Status == DocStatus.Draft && i.InvoiceDate >= from && i.InvoiceDate <= to, ct)
                     + await db.LabourInvoices.CountAsync(i => i.Status == DocStatus.Draft && i.InvoiceDate >= from && i.InvoiceDate <= to, ct)
                     + await db.CreditNotes.CountAsync(i => i.Status == DocStatus.Draft && i.NoteDate >= from && i.NoteDate <= to, ct)
                     + await db.PurchaseBills.CountAsync(i => i.Status == DocStatus.Draft && i.BillDate >= from && i.BillDate <= to, ct)
                     + await db.DebitNotes.CountAsync(i => i.Status == DocStatus.Draft && i.NoteDate >= from && i.NoteDate <= to, ct);
        if (drafts > 0) problems.Add(new("Warning", $"{drafts} draft document{(drafts == 1 ? " is" : "s are")} dated in this period and left out."));
        if (books.Vouchers.Count - vouchers.Count is var openings and > 0)
            problems.Add(new("Warning", $"{openings} journal voucher{(openings == 1 ? "" : "s")} for opening balances left out: enter the opening balances of those ledgers in Tally."));
        var rejections = await db.DebitNotes.CountAsync(d => d.Status == DocStatus.Submitted && d.Kind == DebitNoteKind.Rejection && d.NoteDate >= from && d.NoteDate <= to, ct);
        if (rejections > 0)
            problems.Add(new("Warning", $"{rejections} debit note{(rejections == 1 ? "" : "s")} for rejected goods left out: the purchase bills book only the accepted goods."));
        if (used.Contains(TallyXml.CustomerDeductions) || used.Contains(TallyXml.VendorDeductions))
            problems.Add(new("Warning", $"TDS and other deductions go to the ledgers “{TallyXml.CustomerDeductions}” and “{TallyXml.VendorDeductions}”. " +
                                        "Move whatever isn't TDS (bank charges, exchange or small differences) to its own ledger in Tally."));
        return new Loaded(vouchers, ledgers, problems);
    }
}

public sealed record TallyLedger(string Name, string Group, bool IsParty = false, string? Address = null, string? City = null, string? PostalCode = null,
    string? State = null, string? Country = null, string? Gstin = null, string? Email = null)
{
    /// <summary>Stays the same when the name changes, e.g. "customer:{id}" (<see cref="AccountingBooks"/>).</summary>
    public string Key { get; init; } = "";
}

/// <param name="Amount">Tally's own sign: credit positive, debit negative. A voucher's entries add up to zero.</param>
/// <param name="Bills">Customers and vendors only: the bills the amount belongs to; they add up to it.</param>
public sealed record TallyEntry(string Ledger, decimal Amount, IReadOnlyList<TallyBill>? Bills = null);

/// <param name="Type">New Ref (opens a bill), Agst Ref (settles one) or Advance: Tally's own words.</param>
public sealed record TallyBill(string Name, string Type, decimal Amount);

public sealed record TallyVoucher(string Type, Guid Id, string Number, DateOnly Date, string Party, string? Reference, DateOnly? ReferenceDate, string Route,
    decimal Total, IReadOnlyList<TallyEntry> Entries, string? Narration = null)
{
    /// <summary>What the General Ledger shows for a document without a reference.</summary>
    public string? Remark { get; init; }

    /// <summary>The party's entry, the others that aren't zero, and the rounding to the rupee as whatever is left.</summary>
    public static TallyVoucher Balanced(string type, Guid id, string number, DateOnly date, string party, string? reference, DateOnly? referenceDate, string route,
        decimal partyAmount, params (string Ledger, decimal Amount)[] others)
    {
        var entries = new List<TallyEntry> { new(party, partyAmount, [new(reference ?? number, "New Ref", partyAmount)]) };
        entries.AddRange(others.Select(o => new TallyEntry(o.Ledger, o.Amount)));
        entries.Add(new TallyEntry(TallyXml.RoundOff, -entries.Sum(e => e.Amount)));
        return new TallyVoucher(type, id, number, date, party, reference, referenceDate, route, Math.Abs(partyAmount), entries.Where(e => e.Amount != 0).ToList());
    }

    /// <summary>
    /// A receipt, payment or transfer: the bank's entry, what was deducted, and the other side for both together (the customer's or
    /// vendor's debt shrinks by the money and the deduction).
    /// </summary>
    /// <param name="bankSign">1 = money leaves <paramref name="bank"/> (credit), -1 = it comes in (debit).</param>
    /// <param name="billName">The bill an allocation settles; null when the other side is no customer or vendor.</param>
    public static TallyVoucher Money(string type, BankTransaction t, string other, string bank, int bankSign, Func<BankAllocation, string>? billName,
        string? deductions, string route, string narration)
    {
        var deducted = t.Allocations.Sum(a => a.Deduction);
        List<TallyBill>? bills = null;
        if (billName is not null)
        {
            bills = t.Allocations.Select(a => new TallyBill(billName(a), "Agst Ref", -bankSign * (a.Amount + a.Deduction))).OrderBy(b => b.Name, StringComparer.Ordinal).ToList();
            var advance = t.Amount - t.Allocations.Sum(a => a.Amount);
            if (advance != 0) bills.Add(new TallyBill(t.Number, "Advance", -bankSign * advance));
        }
        var entries = new List<TallyEntry> { new(other, -bankSign * (t.Amount + deducted), bills), new(bank, bankSign * t.Amount) };
        if (deducted != 0) entries.Add(new TallyEntry(deductions!, bankSign * deducted));
        return new TallyVoucher(type, t.Id, t.Number, t.Date, other, t.Reference, null, route, t.Amount, entries, narration);
    }
}

/// <summary>Gives out ledger names. Tally knows a ledger only by its name, in any capitals, so no two may share one.</summary>
public sealed class TallyNames
{
    private static readonly HashSet<string> Reserved = new(TallyXml.Accounts.Select(a => a.Name)
        .Concat(["Cash", GeneralLedgerService.ProfitAndLoss, AccountingBooks.OpeningDifference]), StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _taken = new(Reserved, StringComparer.OrdinalIgnoreCase);
    private bool _cashGiven;

    public static bool IsReserved(string name) => Reserved.Contains(Tidy(name));
    internal static string Tidy(string s) => string.Join(' ', TallyXml.Clean(s).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    /// <summary>Two texts with the same key are the same ledger.</summary>
    public static string Key(string s) => Tidy(s).ToUpperInvariant();

    /// <param name="suffix">Put behind a name that is taken: "Acme (Vendor)"; null = a number, "Acme (2)".</param>
    public string Give(string text, string? suffix)
    {
        var name = Tidy(text);
        if (name.Length == 0) name = "Party";
        var candidate = name;
        if (!_taken.Add(candidate))
        {
            candidate = suffix is null ? $"{name} (2)" : $"{name} ({suffix})";
            for (var n = suffix is null ? 3 : 2; !_taken.Add(candidate); n++) candidate = suffix is null ? $"{name} ({n})" : $"{name} ({suffix} {n})";
        }
        return candidate;
    }

    /// <summary>A cash box called "Cash" is the Cash ledger every Tally company starts with.</summary>
    public string GiveCash(string text)
    {
        if (_cashGiven || Key(text) != "CASH") return Give(text, "Cash box");
        _cashGiven = true;
        return "Cash";
    }
}

/// <summary>
/// The import files, after Tally's "Integration with TallyPrime" samples (help.tallysolutions.com/sample-xml): envelope
/// "Import Data", ISDEEMEDPOSITIVE = debit, dates yyyyMMdd, debits equal to credits.
/// </summary>
public static class TallyXml
{
    public const string Sales = "Sales", ExportSales = "Export Sales", LabourCharges = "Labour Charges Received", Purchases = "Purchases",
        OutputCgst = "Output CGST", OutputSgst = "Output SGST", OutputIgst = "Output IGST", InputCgst = "Input CGST", InputSgst = "Input SGST", InputIgst = "Input IGST",
        Freight = "Freight Inward", Packing = "Packing and Forwarding", Insurance = "Insurance on Purchases", OtherCharges = "Other Purchase Charges",
        CustomerDeductions = "TDS and Deductions by Customers", VendorDeductions = "TDS and Deductions from Vendors", RoundOff = "Rounded Off";

    /// <summary>Our ledgers and the group (present in every Tally company) each belongs to.</summary>
    public static readonly (string Name, string Group)[] Accounts =
    [
        (Sales, "Sales Accounts"), (ExportSales, "Sales Accounts"), (LabourCharges, "Sales Accounts"), (Purchases, "Purchase Accounts"),
        (OutputCgst, "Duties & Taxes"), (OutputSgst, "Duties & Taxes"), (OutputIgst, "Duties & Taxes"),
        (InputCgst, "Duties & Taxes"), (InputSgst, "Duties & Taxes"), (InputIgst, "Duties & Taxes"),
        (Freight, "Direct Expenses"), (Packing, "Direct Expenses"), (Insurance, "Direct Expenses"), (OtherCharges, "Direct Expenses"),
        (CustomerDeductions, "Current Assets"), (VendorDeductions, "Current Liabilities"), (RoundOff, "Indirect Expenses"),
    ];

    /// <summary>A ledger name per party: its own name, or with "(Vendor)" / "(2)" behind it when an earlier one has that name already.</summary>
    public static Dictionary<Guid, string> PartyNames(IReadOnlyList<(Guid Id, string Name)> customers, IReadOnlyList<(Guid Id, string Name)> vendors,
        TallyNames? names = null)
    {
        names ??= new TallyNames();
        var result = new Dictionary<Guid, string>();
        foreach (var c in customers) result[c.Id] = names.Give(c.Name, null);
        foreach (var v in vendors) result[v.Id] = names.Give(v.Name, "Vendor");
        return result;
    }

    public static string MastersFile(IEnumerable<TallyLedger> ledgers) => Envelope("All Masters", ledgers.Select(l =>
    {
        var e = new XElement("LEDGER", new XAttribute("NAME", Clean(l.Name)), new XAttribute("ACTION", "Create"), El("NAME", l.Name), El("PARENT", l.Group));
        if (!l.IsParty) return e;
        e.Add(El("ISBILLWISEON", "Yes"),
            new XElement("MAILINGNAME.LIST", new XAttribute("TYPE", "String"), El("MAILINGNAME", l.Name)));
        var address = (l.Address ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Append(l.City ?? "")
            .Where(s => s.Length > 0).ToList();
        if (address.Count > 0) e.Add(new XElement("ADDRESS.LIST", new XAttribute("TYPE", "String"), address.Select(a => El("ADDRESS", a))));
        void Add(string tag, string? value) { if (!string.IsNullOrWhiteSpace(value)) e.Add(El(tag, value.Trim())); }
        Add("PINCODE", l.PostalCode);
        Add("COUNTRYNAME", l.Country);
        Add("LEDSTATENAME", l.State);
        Add("EMAIL", l.Email);
        var gstin = l.Gstin?.Trim().ToUpperInvariant() ?? "";
        if (GstPayloads.GstinPattern().IsMatch(gstin)) e.Add(El("GSTREGISTRATIONTYPE", "Regular"), El("PARTYGSTIN", gstin));
        return e;
    }));

    public static string VouchersFile(IEnumerable<TallyVoucher> vouchers) => Envelope("Vouchers", vouchers.Select(v =>
    {
        var e = new XElement("VOUCHER", new XAttribute("REMOTEID", v.Id.ToString("D")), new XAttribute("VCHTYPE", v.Type), new XAttribute("ACTION", "Create"),
            new XAttribute("OBJVIEW", "Accounting Voucher View"),
            El("DATE", Date(v.Date)), El("VOUCHERTYPENAME", v.Type), El("VOUCHERNUMBER", v.Number),
            El("REFERENCE", v.Reference ?? v.Number));
        if (v.ReferenceDate is { } r) e.Add(El("REFERENCEDATE", Date(r)));
        e.Add(El("PARTYLEDGERNAME", v.Party), El("PERSISTEDVIEW", "Accounting Voucher View"), El("ISINVOICE", "No"), El("NARRATION", v.Narration ?? $"ERP {v.Number}"));
        foreach (var x in v.Entries)
        {
            var debit = x.Amount < 0 ? "Yes" : "No";
            var entry = new XElement("ALLLEDGERENTRIES.LIST", El("LEDGERNAME", x.Ledger), El("ISDEEMEDPOSITIVE", debit),
                El("ISPARTYLEDGER", x.Bills is not null ? "Yes" : "No"), El("ISLASTDEEMEDPOSITIVE", debit), El("AMOUNT", Amount(x.Amount)));
            foreach (var b in x.Bills ?? [])
                entry.Add(new XElement("BILLALLOCATIONS.LIST", El("NAME", b.Name), El("BILLTYPE", b.Type), El("AMOUNT", Amount(b.Amount))));
            e.Add(entry);
        }
        return e;
    }));

    private static string Envelope(string report, IEnumerable<XElement> messages)
    {
        var doc = new XElement("ENVELOPE",
            new XElement("HEADER", El("TALLYREQUEST", "Import Data")),
            new XElement("BODY", new XElement("IMPORTDATA",
                new XElement("REQUESTDESC", El("REPORTNAME", report)),
                new XElement("REQUESTDATA", messages.Select(m => new XElement("TALLYMESSAGE", m))))));
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + doc;
    }

    private static XElement El(string name, string value) => new(name, Clean(value));
    private static string Date(DateOnly d) => d.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
    private static string Amount(decimal a) => a.ToString("0.00", CultureInfo.InvariantCulture);
    /// <summary>XML has no place for control characters, and one pasted into a name would spoil the whole file.</summary>
    internal static string Clean(string s) => string.Concat(s.Where(c => XmlConvert.IsXmlChar(c) || char.IsSurrogate(c)));
}
