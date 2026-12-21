using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface IGstr1Service
{
    Task<Gstr1Dto> GetAsync(string month, CancellationToken ct);
    /// <summary>The JSON file for the GST portal (Returns › GSTR-1 › Prepare offline › Upload). Refused while there are errors.</summary>
    Task<ExportFileDto> FileAsync(string month, CancellationToken ct);
}

/// <summary>Reports › GSTR-1: a month's outward supplies as the return's tables. Nothing is stored; it is worked out from the issued documents.</summary>
public sealed class Gstr1Service(ErpDbContext db, ITenantContext tenant, IBillingService billing, TimeProvider clock) : IGstr1Service
{
    public async Task<Gstr1Dto> GetAsync(string month, CancellationToken ct)
    {
        var (company, from, docs, series, notes) = await LoadAsync(month, ct);
        return Gstr1Return.Build(company, from, docs, series, notes).Report;
    }

    public async Task<ExportFileDto> FileAsync(string month, CancellationToken ct)
    {
        var (company, from, docs, series, notes) = await LoadAsync(month, ct);
        var r = Gstr1Return.Build(company, from, docs, series, notes);
        if (!r.Report.CanDownload)
            throw new DomainException(r.Report.Problems.FirstOrDefault(p => p.Severity == "Error")?.Message ?? "There is nothing to report in this month.");
        return new ExportFileDto($"GSTR1_{r.Report.Gstin}_{from:MMyyyy}.json", "application/json", r.Json.ToJsonString());
    }

    private async Task<(CompanyDto Company, DateOnly From, List<OutwardDocument> Docs, List<IssuedNumber> Series, List<ExportProblemDto> Notes)>
        LoadAsync(string month, CancellationToken ct)
    {
        await billing.EnsureAsync(PlanFeature.Gstr1, ct);
        if (!DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from) || from.Year < 2017)
            throw new DomainException("Choose a month.");
        var today = clock.BusinessDate();
        if (from > today) throw new DomainException("This month hasn't started yet.");
        var to = from.AddMonths(1).AddDays(-1);
        var company = await db.Organizations.AsNoTracking().Where(o => o.Id == tenant.OrganizationId)
            .Select(o => new CompanyDto(o.Name, o.Address, o.State, o.Phone, o.Email, o.TaxId, o.City, o.PostalCode)).SingleAsync(ct);
        var docs = await OutwardSupplies.LoadAsync(db, company.State, from, to, ct);

        var invoices = await db.SalesInvoices.AsNoTracking().Where(i => i.InvoiceDate >= from && i.InvoiceDate <= to)
            .Select(i => new { i.Id, i.Number, i.Status, i.CancelledAt }).ToListAsync(ct);
        var labour = await db.LabourInvoices.AsNoTracking().Where(i => i.InvoiceDate >= from && i.InvoiceDate <= to)
            .Select(i => new { i.Id, i.Number, i.Status, i.CancelledAt }).ToListAsync(ct);
        var credit = await db.CreditNotes.AsNoTracking().Where(i => i.NoteDate >= from && i.NoteDate <= to)
            .Select(i => new { i.Id, i.Number, i.Status, i.CancelledAt }).ToListAsync(ct);
        var all = invoices.Select(x => (Kind: OutwardKind.Invoice, Route: "/sales/invoices/", Row: x))
            .Concat(labour.Select(x => (Kind: OutwardKind.LabourInvoice, Route: "/sales/labour-work-invoices/", Row: x)))
            .Concat(credit.Select(x => (Kind: OutwardKind.CreditNote, Route: "/sales/credit-notes/", Row: x))).ToList();

        var notes = new List<ExportProblemDto>();
        if (to >= today) notes.Add(new("Warning", "This month isn't over yet: documents issued until its last day still belong in the return."));
        var drafts = all.Count(x => x.Row.Status == DocStatus.Draft);
        if (drafts > 0) notes.Add(new("Warning", $"{drafts} draft document{(drafts == 1 ? " is" : "s are")} dated in this month and not in the return. Issue or delete {(drafts == 1 ? "it" : "them")} first."));
        foreach (var (_, route, x) in all.Where(x => x.Row.Status == DocStatus.Cancelled && x.Row.CancelledAt is { } at
                     && DateOnly.FromDateTime(at.AddMinutes(330)) > to))
            notes.Add(new("Warning", $"Cancelled on {x.CancelledAt!.Value.AddMinutes(330):dd MMM yyyy}, after the month ended. If the month is already filed with it, correct it in the next return.",
                x.Number, route + x.Id));
        return (company, from, docs,
            all.Where(x => x.Row.Status != DocStatus.Draft).Select(x => new IssuedNumber(x.Kind, x.Row.Number, x.Row.Status == DocStatus.Cancelled)).ToList(), notes);
    }
}

public sealed record IssuedNumber(string Kind, string Number, bool Cancelled);

/// <summary>
/// Builds the GSTR-1 tables and the file the GST Offline Tool writes for them. GSTN publishes no schema for that file: the
/// names and shapes follow what is known of tool version 3.2.4, and the portal checks the file again on upload.
/// </summary>
public static partial class Gstr1Return
{
    public const string ToolVersion = "GST3.2.4";

    [GeneratedRegex(@"^(?<pre>.*?)(?<n>\d+)(?<post>/\d{4}-\d{2})?$")]
    private static partial Regex NumberPattern();
    [GeneratedRegex(@"^[A-Z0-9]{6}$")]
    private static partial Regex PortPattern();
    [GeneratedRegex(@"^\d{3,7}$")]
    private static partial Regex ShippingBillPattern();

    /// <summary>The GST rates the return accepts.</summary>
    private static readonly decimal[] Rates = [0, 0.1m, 0.25m, 1, 1.5m, 3, 5, 6, 7.5m, 12, 18, 28, 40];

    private static readonly (string Key, string Table, string Name)[] Sections =
    [
        ("b2b", "4A", "Registered customers (B2B)"),
        ("b2cl", "5", "Large invoices to unregistered customers in other states (B2CL)"),
        ("exp", "6A", "Exports"),
        ("b2cs", "7", "Other unregistered customers (B2CS)"),
        ("nil", "8", "Nil rated (0% GST)"),
        ("cdnr", "9B", "Credit notes to registered customers"),
        ("cdnur", "9B", "Credit notes on exports and large B2C invoices"),
    ];

    private sealed record Row(string Section, OutwardDocument Doc, string Pos, IReadOnlyList<OutwardLine> Lines)
    {
        public int Sign => Doc.IsCredit ? -1 : 1;
    }

    private record struct Sum(decimal Taxable, decimal Igst, decimal Cgst, decimal Sgst)
    {
        public static Sum Of(IEnumerable<OutwardLine> lines, int sign = 1) => lines.Aggregate(default(Sum), (s, l) =>
            new Sum(s.Taxable + sign * l.Taxable, s.Igst + sign * l.Igst, s.Cgst + sign * l.Cgst, s.Sgst + sign * l.Sgst));
        public static Sum operator +(Sum a, Sum b) => new(a.Taxable + b.Taxable, a.Igst + b.Igst, a.Cgst + b.Cgst, a.Sgst + b.Sgst);
    }

    public static (Gstr1Dto Report, JsonObject Json) Build(CompanyDto company, DateOnly month, IReadOnlyList<OutwardDocument> docs,
        IReadOnlyList<IssuedNumber> numbers, IReadOnlyList<ExportProblemDto>? notes = null)
    {
        var problems = new List<ExportProblemDto>();
        var gstin = company.TaxId?.Trim().ToUpperInvariant();
        var home = GstPayloads.StateCode(company.State);
        const string companyRoute = "/settings/company";
        if (gstin is null || !GstPayloads.GstinPattern().IsMatch(gstin))
            problems.Add(new("Error", "Enter your company's 15-character GSTIN in Settings › Company.", null, companyRoute));
        else if (home is not null && gstin[..2] != home)
            problems.Add(new("Error", $"Your GSTIN belongs to another state than {company.State}.", null, companyRoute));
        else if (!GstPayloads.HasValidCheckDigit(gstin))
            problems.Add(new("Warning", "The last character of your GSTIN doesn't fit the others: check it for a typing mistake.", null, companyRoute));
        if (home is null) problems.Add(new("Error", "Choose your company's state in Settings › Company: it decides CGST + SGST or IGST.", null, companyRoute));

        var rows = docs.SelectMany(d => Place(d, home ?? "", gstin, problems)).ToList();
        if (docs.SelectMany(d => d.Lines).Any(l => l.Hsn?.Length == 4))
            problems.Add(new("Warning", "Some HSN / SAC codes have 4 digits. That is enough up to ₹5 crore turnover last year; above it the portal wants 6."));
        problems.AddRange(notes ?? []);

        var hsn = HsnRows(rows);
        var series = Series(numbers);
        var sections = Sections.Select(s =>
        {
            var mine = rows.Where(r => r.Section == s.Key).ToList();
            // Credit notes have a table of their own, where they count as positive; inside B2CS and nil rated they are deducted.
            var t = mine.Aggregate(default(Sum), (a, r) => a + Sum.Of(r.Lines, s.Key is "cdnr" or "cdnur" ? 1 : r.Sign));
            return new Gstr1SectionDto(s.Key, s.Table, s.Name, mine.Select(r => r.Doc.Id).Distinct().Count(), t.Taxable, t.Igst, t.Cgst, t.Sgst);
        }).Where(s => s.Documents > 0).ToList();
        var net = rows.Aggregate(default(Sum), (a, r) => a + Sum.Of(r.Lines, r.Sign));

        var report = new Gstr1Dto(month.ToString("yyyy-MM", CultureInfo.InvariantCulture), gstin, company.Name, sections,
            new Gstr1SectionDto("total", "", "Net of credit notes", docs.Select(d => d.Id).Distinct().Count(), net.Taxable, net.Igst, net.Cgst, net.Sgst),
            rows.OrderBy(r => Array.FindIndex(Sections, s => s.Key == r.Section)).ThenBy(r => r.Doc.Date).ThenBy(r => r.Doc.Number).Select(r =>
            {
                var t = Sum.Of(r.Lines);
                return new Gstr1DocumentDto(r.Section, r.Doc.Kind, r.Doc.Id, r.Doc.Number, r.Doc.Date, r.Doc.Party, r.Doc.Gstin, PlaceName(r.Pos),
                    t.Taxable, t.Igst, t.Cgst, t.Sgst, r.Doc.Value, r.Doc.Route);
            }).ToList(),
            hsn, series, problems, numbers.Count > 0 && problems.All(p => p.Severity != "Error"));
        return (report, Json(report, month, rows, home ?? ""));
    }

    private static string PlaceName(string code) => code == "96" ? "Outside India" : IndianStates.All.FirstOrDefault(s => s.GstCode == code)?.Name ?? "?";

    /// <summary>The table(s) a document belongs in, and everything the portal would refuse it for.</summary>
    private static IEnumerable<Row> Place(OutwardDocument d, string home, string? ownGstin, List<ExportProblemDto> problems)
    {
        void Problem(string severity, string message) => problems.Add(new(severity, message, d.Number, d.Route));
        foreach (var l in d.Lines)
        {
            if (l.Hsn is null || !GstPayloads.HsnPattern().IsMatch(l.Hsn))
                Problem("Error", $"{l.Item} has no valid HSN / SAC code (4, 6 or 8 digits) on this document.");
            if (!Rates.Contains(l.TaxRate)) Problem("Error", $"{l.Item} is charged {l.TaxRate:0.##}% GST, which is not a GST rate.");
        }

        if (d.IsExport)
        {
            if (!d.IsCredit && (d.ShippingBillNo is null || d.ShippingBillDate is null))
                Problem("Warning", "No shipping bill number and date yet. The return can be filed without them, but an IGST refund needs them.");
            else if (!d.IsCredit && Shipping(d) is null)
                Problem("Warning", "The shipping bill is left out of the file: it needs a 6-character port code (INNSA1) as port of loading and a number of 3 to 7 digits.");
            return [new Row(d.IsCredit ? "cdnur" : "exp", d, "96", d.Lines)];
        }

        var pos = IndianStates.All.FirstOrDefault(s => s.Name == d.State)?.GstCode;   // already read with the country: no aliases here
        if (pos is null)
        {
            if (!string.IsNullOrWhiteSpace(d.State)) Problem("Error", $"{d.State} is not an Indian state: correct the customer, or make this an export invoice.");
            else Problem("Warning", "The customer has no state: reported as a sale in your own state, as it was taxed.");
            pos = home;
        }
        if (d.Gstin is { } g)
        {
            if (!GstPayloads.GstinPattern().IsMatch(g)) Problem("Error", $"The customer's GSTIN {g} is not valid.");
            else if (g == ownGstin) Problem("Error", "The customer has your own GSTIN.");
            else
            {
                if (!GstPayloads.HasValidCheckDigit(g)) Problem("Warning", $"The last character of the customer's GSTIN {g} doesn't fit the others: check it for a typing mistake.");
                if (g[..2] != pos) Problem("Warning", $"The customer's GSTIN belongs to another state than {PlaceName(pos)}, the state the tax was worked out for.");
            }
        }

        var taxed = d.Lines.Where(l => l.TaxRate != 0).ToList();
        var nil = d.Lines.Where(l => l.TaxRate == 0).ToList();
        if (nil.Count > 0)
            Problem("Warning", $"{string.Join(", ", nil.Select(l => l.Item).Distinct())} at 0% GST: reported as nil rated. Check that the item's GST rate isn't just missing.");
        var rows = new List<Row>();
        if (taxed.Count > 0)
            rows.Add(new Row(d.Gstin is not null ? d.IsCredit ? "cdnr" : "b2b" : d.LargeB2C ? d.IsCredit ? "cdnur" : "b2cl" : "b2cs", d, pos, taxed));
        if (nil.Count > 0) rows.Add(new Row("nil", d, pos, nil));
        return rows;
    }

    /// <summary>Table 12: per HSN, unit and rate, registered customers apart from all others. Services have no quantity.</summary>
    private static List<Gstr1HsnDto> HsnRows(IEnumerable<Row> rows) => rows
        .SelectMany(r => r.Lines.Select(l => (Registered: r.Doc.Gstin is not null, Hsn: l.Hsn ?? "", Unit: l.IsService ? "NA" : GstPayloads.Unit(l.Unit),
            l.TaxRate, r.Sign, Line: l)))
        .GroupBy(x => (x.Registered, x.Hsn, x.Unit, x.TaxRate))
        .OrderByDescending(g => g.Key.Registered).ThenBy(g => g.Key.Hsn, StringComparer.Ordinal).ThenBy(g => g.Key.TaxRate).ThenBy(g => g.Key.Unit, StringComparer.Ordinal)
        .Select(g => new Gstr1HsnDto(g.Key.Registered, g.Key.Hsn, g.Key.Unit, g.Sum(x => x.Line.IsService ? 0 : x.Sign * x.Line.Quantity), g.Key.TaxRate,
            g.Sum(x => x.Sign * x.Line.Taxable), g.Sum(x => x.Sign * x.Line.Igst), g.Sum(x => x.Sign * x.Line.Cgst), g.Sum(x => x.Sign * x.Line.Sgst)))
        .ToList();

    /// <summary>
    /// Table 13. A number missing from the middle (a deleted draft, a document of another month) starts a new run, so that
    /// "from, to, total" always add up.
    /// </summary>
    private static List<Gstr1SeriesDto> Series(IEnumerable<IssuedNumber> numbers)
    {
        var result = new List<Gstr1SeriesDto>();
        var parsed = numbers.Select(n => (n, m: NumberPattern().Match(n.Number)))
            .Select(x => (x.n, Key: (x.n.Kind, Pre: x.m.Groups["pre"].Value, Post: x.m.Groups["post"].Value),
                Seq: long.TryParse(x.m.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0));
        foreach (var g in parsed.GroupBy(x => x.Key).OrderBy(g => g.Key.Kind == OutwardKind.CreditNote).ThenByDescending(g => g.Key.Kind).ThenBy(g => g.Key.Pre))
        {
            var run = new List<IssuedNumber>();
            long previous = 0;
            void Close()
            {
                if (run.Count > 0) result.Add(new(g.Key.Kind, run[0].Number, run[^1].Number, run.Count, run.Count(n => n.Cancelled)));
                run = [];
            }
            foreach (var x in g.OrderBy(x => x.Seq))
            {
                if (run.Count > 0 && x.Seq != previous + 1) Close();
                run.Add(x.n);
                previous = x.Seq;
            }
            Close();
        }
        return result;
    }

    // ------------------------------------------------------------------ the file

    private static string Date(DateOnly d) => d.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);
    /// <summary>1500.00 → 1500, 12.50 → 12.5.</summary>
    private static decimal N(decimal d) => d / 1.0000000000000000000000000000m;

    private static JsonObject Detail(decimal rate, Sum t, bool inter)
    {
        var o = new JsonObject { ["txval"] = N(t.Taxable), ["rt"] = N(rate) };
        if (inter) o["iamt"] = N(t.Igst);
        else (o["camt"], o["samt"]) = (N(t.Cgst), N(t.Sgst));
        o["csamt"] = 0;
        return o;
    }

    /// <summary>One entry per GST rate; the offline tool numbers them rate × 100 + 1.</summary>
    private static JsonArray Items(Row r, bool flat = false) => new(r.Lines.GroupBy(l => l.TaxRate).OrderByDescending(g => g.Key).Select(g =>
        flat ? Detail(g.Key, Sum.Of(g), true)
             : (JsonNode)new JsonObject { ["num"] = (int)(g.Key * 100) + 1, ["itm_det"] = Detail(g.Key, Sum.Of(g), r.Doc.InterState) }).ToArray());

    private static (string Port, string Number, DateOnly Date)? Shipping(OutwardDocument d)
    {
        var port = d.PortCode?.Trim().ToUpperInvariant() ?? "";
        return PortPattern().IsMatch(port) && ShippingBillPattern().IsMatch(d.ShippingBillNo ?? "") && d.ShippingBillDate is { } date ? (port, d.ShippingBillNo!, date) : null;
    }

    private static JsonObject Json(Gstr1Dto report, DateOnly month, IReadOnlyList<Row> rows, string home)
    {
        static JsonArray Array(IEnumerable<JsonObject> items) => new(items.ToArray<JsonNode>());
        IEnumerable<Row> In(string section) => rows.Where(r => r.Section == section).OrderBy(r => r.Doc.Date).ThenBy(r => r.Doc.Number, StringComparer.Ordinal);
        static JsonObject Invoice(Row r) => new() { ["inum"] = r.Doc.Number, ["idt"] = Date(r.Doc.Date), ["val"] = N(r.Doc.Value) };
        static JsonObject Note(Row r) => new() { ["nt_num"] = r.Doc.Number, ["nt_dt"] = Date(r.Doc.Date), ["ntty"] = "C", ["val"] = N(r.Doc.Value) };

        var json = new JsonObject
        {
            ["gstin"] = report.Gstin, ["fp"] = month.ToString("MMyyyy", CultureInfo.InvariantCulture), ["version"] = ToolVersion, ["hash"] = "hash",
        };
        void Add(string key, JsonArray list) { if (list.Count > 0) json[key] = list; }

        Add("b2b", Array(In("b2b").GroupBy(r => r.Doc.Gstin).Select(g => new JsonObject
        {
            ["ctin"] = g.Key,
            ["inv"] = Array(g.Select(r => With(Invoice(r), ("pos", r.Pos), ("rchrg", "N"), ("inv_typ", "R"), ("itms", Items(r))))),
        })));
        Add("b2cl", Array(In("b2cl").GroupBy(r => r.Pos).Select(g => new JsonObject
        {
            ["pos"] = g.Key, ["inv"] = Array(g.Select(r => With(Invoice(r), ("itms", Items(r))))),
        })));
        Add("b2cs", Array(In("b2cs").SelectMany(r => r.Lines.Select(l => (r, l)))
            .GroupBy(x => (x.r.Pos, x.r.Doc.InterState, x.l.TaxRate)).OrderBy(g => g.Key.Pos, StringComparer.Ordinal).ThenBy(g => g.Key.TaxRate)
            .Select(g => (g.Key, Sum: g.Aggregate(default(Sum), (a, x) => a + Sum.Of([x.l], x.r.Sign))))
            .Where(x => x.Sum != default)
            .Select(x => With(new JsonObject { ["sply_ty"] = x.Key.InterState ? "INTER" : "INTRA", ["typ"] = "OE", ["pos"] = x.Key.Pos },
                Detail(x.Key.TaxRate, x.Sum, x.Key.InterState)))));
        Add("exp", Array(In("exp").GroupBy(r => r.Doc.ExportTaxMode == ExportTaxMode.Lut ? "WOPAY" : "WPAY").Select(g => new JsonObject
        {
            ["exp_typ"] = g.Key,
            ["inv"] = Array(g.Select(r =>
            {
                var o = Invoice(r);
                if (Shipping(r.Doc) is { } s) (o["sbpcode"], o["sbnum"], o["sbdt"]) = (s.Port, s.Number, Date(s.Date));
                o["itms"] = Items(r, flat: true);
                return o;
            })),
        })));
        Add("cdnr", Array(In("cdnr").GroupBy(r => r.Doc.Gstin).Select(g => new JsonObject
        {
            ["ctin"] = g.Key,
            ["nt"] = Array(g.Select(r => With(Note(r), ("pos", r.Pos), ("rchrg", "N"), ("inv_typ", "R"), ("itms", Items(r))))),
        })));
        Add("cdnur", Array(In("cdnur").Select(r =>
        {
            var o = Note(r);
            o["typ"] = !r.Doc.IsExport ? "B2CL" : r.Doc.ExportTaxMode == ExportTaxMode.Lut ? "EXPWOP" : "EXPWP";
            if (!r.Doc.IsExport) o["pos"] = r.Pos;
            o["itms"] = Items(r);
            return o;
        })));
        var nil = Array(In("nil").GroupBy(r => (r.Doc.InterState ? "INTR" : "INTRA") + (r.Doc.Gstin is null ? "B2C" : "B2B")).Select(g => new JsonObject
        {
            ["sply_ty"] = g.Key, ["nil_amt"] = N(g.Sum(r => r.Sign * r.Lines.Sum(l => l.Taxable))), ["expt_amt"] = 0, ["ngsup_amt"] = 0,
        }));
        if (nil.Count > 0) json["nil"] = new JsonObject { ["inv"] = nil };

        var kinds = report.Series.GroupBy(s => s.Kind == OutwardKind.CreditNote).OrderBy(g => g.Key).Select(g => new JsonObject
        {
            ["doc_num"] = g.Key ? 5 : 1, ["doc_typ"] = g.Key ? "Credit Note" : "Invoices for outward supply",
            ["docs"] = Array(g.Select((s, i) => new JsonObject
            {
                ["num"] = i + 1, ["from"] = s.From, ["to"] = s.To, ["totnum"] = s.Total, ["cancel"] = s.Cancelled, ["net_issue"] = s.Total - s.Cancelled,
            })),
        });
        if (report.Series.Count > 0) json["doc_issue"] = new JsonObject { ["doc_det"] = Array(kinds) };

        var hsn = new JsonObject();
        foreach (var g in report.Hsn.GroupBy(h => h.Registered))
            hsn[g.Key ? "hsn_b2b" : "hsn_b2c"] = Array(g.Select((h, i) => new JsonObject
            {
                ["num"] = i + 1, ["hsn_sc"] = h.Hsn, ["uqc"] = h.Unit, ["qty"] = h.Quantity, ["rt"] = N(h.TaxRate), ["txval"] = N(h.Taxable),
                ["iamt"] = N(h.Igst), ["camt"] = N(h.Cgst), ["samt"] = N(h.Sgst), ["csamt"] = 0,
            }));
        if (hsn.Count > 0) json["hsn"] = hsn;
        return json;
    }

    private static JsonObject With(JsonObject o, params (string Key, JsonNode Value)[] more)
    {
        foreach (var (k, v) in more) o[k] = v;
        return o;
    }

    private static JsonObject With(JsonObject o, JsonObject more)
    {
        foreach (var (k, v) in more) o[k] = v?.DeepClone();
        return o;
    }
}
