using Erp.Api.Data;
using Erp.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public static class OutwardKind
{
    public const string Invoice = "Sales Invoice";
    public const string LabourInvoice = "Labour Invoice";
    public const string CreditNote = "Credit Note";
}

public sealed record OutwardLine(string Item, string? Hsn, string? Unit, int Quantity, decimal TaxRate, decimal Taxable, decimal Igst, decimal Cgst, decimal Sgst)
{
    public bool IsService => Hsn?.Trim().StartsWith("99", StringComparison.Ordinal) == true;
    public decimal Tax => Igst + Cgst + Sgst;
}

/// <summary>
/// One issued sales invoice, labour invoice or credit note as GST sees it. Amounts of a credit note are positive. A credit
/// note over invoices with different GST details (the customer registered in between) comes back once per set of details.
/// </summary>
/// <param name="State">The official name of an Indian state; a foreign party's state as typed (read with its country).</param>
/// <param name="Value">What the document adds up to, in whole rupees for a whole document.</param>
/// <param name="LargeB2C">Unregistered customer in another state, above the limit for being listed one by one (a credit note: its invoice was).</param>
public sealed record OutwardDocument(string Kind, Guid Id, string Number, DateOnly Date, Guid CustomerId, string Party, string? Gstin, string? State,
    bool IsExport, string? ExportTaxMode, bool InterState, bool LargeB2C, decimal Value, decimal DocumentTotal, IReadOnlyList<OutwardLine> Lines)
{
    public bool IsCredit => Kind == OutwardKind.CreditNote;
    public string? PortCode { get; init; }
    public string? ShippingBillNo { get; init; }
    public DateOnly? ShippingBillDate { get; init; }
    public decimal Taxable => Lines.Sum(l => l.Taxable);
    public string Route => Kind switch
    {
        OutwardKind.Invoice => $"/sales/invoices/{Id}",
        OutwardKind.LabourInvoice => $"/sales/labour-work-invoices/{Id}",
        _ => $"/sales/credit-notes/{Id}",
    };
}

/// <summary>The issued outward supplies of a period, read once for both GSTR-1 and Tally so the two can't disagree.</summary>
public static class OutwardSupplies
{
    /// <summary>B2C invoices to another state are listed one by one above this value: ₹2.5 lakh until July 2024, ₹1 lakh since.</summary>
    public static decimal LargeB2CLimit(DateOnly invoiceDate) => invoiceDate < new DateOnly(2024, 8, 1) ? 250_000 : 100_000;

    public static async Task<List<OutwardDocument>> LoadAsync(ErpDbContext db, string? companyState, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var docs = new List<OutwardDocument>();

        var invoices = await db.SalesInvoices.AsNoTracking().Include(i => i.Customer).Include(i => i.Lines).ThenInclude(l => l.Product!).ThenInclude(p => p.Uom).AsSplitQuery()
            .Where(i => i.Status == DocStatus.Submitted && i.InvoiceDate >= from && i.InvoiceDate <= to)
            .OrderBy(i => i.InvoiceDate).ThenBy(i => i.Number).ToListAsync(ct);
        foreach (var i in invoices)
        {
            var inter = InterState(i, companyState);
            docs.Add(new OutwardDocument(OutwardKind.Invoice, i.Id, i.Number, i.InvoiceDate, i.CustomerId, i.BillingName, Gstin(i.BillingTaxId, i.InvoiceType),
                IndianStates.Normalize(i.BillingState, i.BillingCountry), i.InvoiceType == InvoiceType.Export, i.ExportTaxMode, inter, IsLarge(i, inter), i.GrandTotal, i.GrandTotal,
                i.Lines.OrderBy(l => l.LineNo)
                    .Select(l => Line(l.Product!.Name, l.HsnCode, l.Product.Uom?.Code, l.Quantity, l.TaxRate, l.Amount, l.TaxAmount, inter)).ToList())
            {
                PortCode = i.PortOfLoading, ShippingBillNo = i.ShippingBillNo, ShippingBillDate = i.ShippingBillDate,
            });
        }

        var labour = await db.LabourInvoices.AsNoTracking().Include(i => i.Customer).Include(i => i.Lines)
            .Where(i => i.Status == DocStatus.Submitted && i.InvoiceDate >= from && i.InvoiceDate <= to)
            .OrderBy(i => i.InvoiceDate).ThenBy(i => i.Number).ToListAsync(ct);
        foreach (var i in labour)
        {
            var inter = SalesInvoiceService.IsInterState(companyState, i.BillingState, i.BillingCountry);
            var gstin = Gstin(i.BillingTaxId, InvoiceType.Domestic);
            docs.Add(new OutwardDocument(OutwardKind.LabourInvoice, i.Id, i.Number, i.InvoiceDate, i.CustomerId, i.BillingName, gstin,
                IndianStates.Normalize(i.BillingState, i.BillingCountry),
                false, null, inter, gstin is null && inter && i.GrandTotal > LargeB2CLimit(i.InvoiceDate), i.GrandTotal, i.GrandTotal,
                i.Lines.OrderBy(l => l.LineNo).Select(l => Line(l.Process, l.SacCode, null, l.Quantity, l.TaxRate, l.Amount, l.TaxAmount, inter)).ToList()));
        }

        var notes = await db.CreditNotes.AsNoTracking().Include(n => n.Lines).ThenInclude(l => l.Product!).ThenInclude(p => p.Uom).AsSplitQuery()
            .Where(n => n.Status == DocStatus.Submitted && n.NoteDate >= from && n.NoteDate <= to)
            .OrderBy(n => n.NoteDate).ThenBy(n => n.Number).ToListAsync(ct);
        var invoiceIds = notes.SelectMany(n => n.Lines).Select(l => l.SalesInvoiceId).Distinct().ToList();
        var credited = await db.SalesInvoices.AsNoTracking().Include(i => i.Customer).Include(i => i.Lines).Where(i => invoiceIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        foreach (var n in notes)
        {
            // GST of a credit note follows the invoice it corrects: its customer details, its HSN code and its kind of tax.
            var parts = n.Lines.OrderBy(l => l.LineNo).GroupBy(l =>
            {
                var i = credited[l.SalesInvoiceId];
                var inter = InterState(i, companyState);
                return new
                {
                    Gstin = Gstin(i.BillingTaxId, i.InvoiceType), State = IndianStates.Normalize(i.BillingState, i.BillingCountry), i.InvoiceType, i.ExportTaxMode,
                    Inter = inter, Large = IsLarge(i, inter),
                };
            }).ToList();
            foreach (var p in parts)
            {
                var lines = p.Select(l => Line(l.Product!.Name, credited[l.SalesInvoiceId].Lines.First(x => x.Id == l.SalesInvoiceLineId).HsnCode,
                    l.Product.Uom?.Code, n.Kind == CreditNoteKind.SalesReturn ? l.Quantity : 0, l.TaxRate, l.Amount, l.TaxAmount, p.Key.Inter)).ToList();
                docs.Add(new OutwardDocument(OutwardKind.CreditNote, n.Id, n.Number, n.NoteDate, n.CustomerId, credited[p.First().SalesInvoiceId].BillingName,
                    p.Key.Gstin, p.Key.State, p.Key.InvoiceType == InvoiceType.Export, p.Key.ExportTaxMode, p.Key.Inter, p.Key.Large,
                    parts.Count == 1 ? n.GrandTotal : lines.Sum(l => l.Taxable + l.Tax), n.GrandTotal, lines));
            }
        }
        return docs;
    }

    private static bool InterState(SalesInvoice i, string? companyState) =>
        i.InvoiceType == InvoiceType.Export || SalesInvoiceService.IsInterState(companyState, i.BillingState, i.BillingCountry);

    private static bool IsLarge(SalesInvoice i, bool inter) =>
        inter && i.InvoiceType != InvoiceType.Export && Gstin(i.BillingTaxId, i.InvoiceType) is null && i.GrandTotal > LargeB2CLimit(i.InvoiceDate);

    /// <summary>A foreign customer's tax number is not a GSTIN.</summary>
    private static string? Gstin(string? taxId, string invoiceType) =>
        invoiceType == InvoiceType.Export || string.IsNullOrWhiteSpace(taxId) ? null : taxId.Trim().ToUpperInvariant();

    private static OutwardLine Line(string item, string? hsn, string? unit, int quantity, decimal taxRate, decimal taxable, decimal tax, bool inter)
    {
        var t = GstPayloads.Split(tax, inter);
        return new OutwardLine(item, hsn?.Trim(), unit, quantity, taxRate, taxable, t.Igst, t.Cgst, t.Sgst);
    }
}
