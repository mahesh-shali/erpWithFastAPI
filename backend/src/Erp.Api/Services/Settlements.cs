using System.Linq.Expressions;
using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

/// <summary>
/// What issued invoices and booked bills still owe: total − credit / debit notes − receipts / payments. Worked out from the
/// documents every time. Debit notes of kind Rejection don't count: a purchase bill books only accepted quantities, so rejected
/// goods were never part of what it owes.
/// </summary>
internal static class Settlements
{
    internal sealed class Row
    {
        public string Kind { get; init; } = default!;
        public Guid DocumentId { get; init; }
        public string Number { get; init; } = default!;
        public string? Reference { get; init; }
        public DateOnly Date { get; init; }
        public DateOnly? DueDate { get; init; }
        public Guid PartyId { get; init; }
        public string Party { get; init; } = default!;
        public string Status { get; init; } = default!;
        public decimal Total { get; init; }
        public decimal Noted { get; init; }
        public decimal Settled { get; init; }
        public decimal Outstanding => Total - Noted - Settled;
        public OpenItemDto ToDto() => new(Kind, DocumentId, Number, Reference, Date, DueDate, PartyId, Party, Total, Noted, Settled, Outstanding);
    }

    /// <summary>The rows that still owe something, for SQL (Outstanding itself is worked out in memory).</summary>
    internal static readonly Expression<Func<Row, bool>> StillOpen = r => r.Status == DocStatus.Submitted && r.Total - r.Noted - r.Settled > 0;

    /// <param name="except">Leave this transaction's own allocations out (while they are being replaced).</param>
    internal static IQueryable<Row> Rows(this ErpDbContext db, string kind, Guid? except = null)
    {
        var live = db.BankAllocations.Where(a => a.BankTransaction!.Status == DocStatus.Submitted && (except == null || a.BankTransactionId != except));
        // A note's round-off goes with its first line, so the notes add up to their printed totals.
        var credits = from l in db.CreditNoteLines
                      join n in db.CreditNotes on l.CreditNoteId equals n.Id
                      where n.Status == DocStatus.Submitted
                      select new { l.SalesInvoiceId, Value = l.Amount + l.TaxAmount + (l.LineNo == 1 ? n.RoundOff : 0m) };
        var debits = from l in db.DebitNoteLines
                     join n in db.DebitNotes on l.DebitNoteId equals n.Id
                     where n.Status == DocStatus.Submitted && l.PurchaseBillLineId != null
                     select new { l.SourceDocumentId, Value = l.Amount + l.TaxAmount + (l.LineNo == 1 ? n.RoundOff : 0m) };
        return kind switch
        {
            SettlementKind.SalesInvoice => db.SalesInvoices.AsNoTracking().Select(d => new Row
            {
                Kind = SettlementKind.SalesInvoice, DocumentId = d.Id, Number = d.Number, Reference = null, Date = d.InvoiceDate, DueDate = d.DueDate,
                PartyId = d.CustomerId, Party = d.Customer!.Name, Status = d.Status, Total = d.GrandTotal,
                Noted = credits.Where(c => c.SalesInvoiceId == d.Id).Sum(c => c.Value),
                Settled = live.Where(a => a.SalesInvoiceId == d.Id).Sum(a => a.Amount + a.Deduction),
            }),
            SettlementKind.LabourInvoice => db.LabourInvoices.AsNoTracking().Select(d => new Row
            {
                Kind = SettlementKind.LabourInvoice, DocumentId = d.Id, Number = d.Number, Reference = null, Date = d.InvoiceDate, DueDate = d.DueDate,
                PartyId = d.CustomerId, Party = d.Customer!.Name, Status = d.Status, Total = d.GrandTotal, Noted = 0,
                Settled = live.Where(a => a.LabourInvoiceId == d.Id).Sum(a => a.Amount + a.Deduction),
            }),
            SettlementKind.PurchaseBill => db.PurchaseBills.AsNoTracking().Select(d => new Row
            {
                Kind = SettlementKind.PurchaseBill, DocumentId = d.Id, Number = d.Number, Reference = d.VendorInvoiceNo, Date = d.BillDate, DueDate = d.DueDate,
                PartyId = d.VendorId, Party = d.Vendor!.Name, Status = d.Status, Total = d.GrandTotal,
                Noted = debits.Where(c => c.SourceDocumentId == d.Id).Sum(c => c.Value),
                Settled = live.Where(a => a.PurchaseBillId == d.Id).Sum(a => a.Amount + a.Deduction),
            }),
            SettlementKind.ExpenseBill => db.ExpenseBills.AsNoTracking().Select(d => new Row
            {
                Kind = SettlementKind.ExpenseBill, DocumentId = d.Id, Number = d.Number, Reference = d.VendorBillNo, Date = d.BillDate, DueDate = d.DueDate,
                PartyId = d.VendorId, Party = d.Vendor!.Name, Status = d.Status, Total = d.GrandTotal, Noted = 0,
                Settled = live.Where(a => a.ExpenseBillId == d.Id).Sum(a => a.Amount + a.Deduction),
            }),
            _ => throw new DomainException("Unknown document kind."),
        };
    }

    internal static IQueryable<BankAllocation> Of(this IQueryable<BankAllocation> allocations, string kind, Guid documentId) => kind switch
    {
        SettlementKind.SalesInvoice => allocations.Where(a => a.SalesInvoiceId == documentId),
        SettlementKind.LabourInvoice => allocations.Where(a => a.LabourInvoiceId == documentId),
        SettlementKind.PurchaseBill => allocations.Where(a => a.PurchaseBillId == documentId),
        SettlementKind.ExpenseBill => allocations.Where(a => a.ExpenseBillId == documentId),
        _ => throw new DomainException("Unknown document kind."),
    };

    internal static (string Kind, Guid Id) Document(this BankAllocation a) =>
        a.SalesInvoiceId is { } s ? (SettlementKind.SalesInvoice, s)
        : a.LabourInvoiceId is { } l ? (SettlementKind.LabourInvoice, l)
        : a.PurchaseBillId is { } p ? (SettlementKind.PurchaseBill, p)
        : (SettlementKind.ExpenseBill, a.ExpenseBillId!.Value);

    /// <summary>
    /// Refuses a credit / debit note that would take more off a document than it still owes once money is set against it: what
    /// owed would go below zero and the document would drop out of the open items, with the excess nowhere. The user takes that much
    /// off the receipt or payment first (it then stays with the party as an advance). Without receipts or payments only a note's
    /// own round-off can go over, which is left alone. Call it under the documents' row locks, as receipts and payments take them.
    /// </summary>
    /// <param name="parts">The note's value per document: line amount + tax, the note's round-off on its first line (as in <see cref="Rows"/>).</param>
    internal static async Task EnsureNoteFitsAsync(this ErpDbContext db, string kind, IEnumerable<(Guid DocumentId, decimal Value)> parts, CancellationToken ct)
    {
        var byDocument = parts.GroupBy(p => p.DocumentId).ToDictionary(g => g.Key, g => g.Sum(p => p.Value));
        var ids = byDocument.Keys.ToList();
        var rows = await db.Rows(kind).Where(r => ids.Contains(r.DocumentId)).ToListAsync(ct);
        foreach (var r in rows.OrderBy(r => r.Number, StringComparer.Ordinal))
        {
            var excess = byDocument[r.DocumentId] - r.Outstanding;
            if (excess <= 0 || r.Settled <= 0) continue;
            var (money, verb) = kind == SettlementKind.SalesInvoice ? ("receipts", "received") : ("payments", "paid");
            throw new DomainException($"{r.Number} still owes only {Math.Max(0, r.Outstanding):0.00}, but this note takes {byDocument[r.DocumentId]:0.00} off it " +
                                      $"({r.Settled:0.00} is already {verb} against it). Take at least {excess:0.00} off its {money} first; " +
                                      "that money then stays with the party as an advance.");
        }
    }

    /// <summary>
    /// Refuses cancelling a document money is set against. Call it under the document's row lock: receipts and payments take the
    /// same lock before they allocate.
    /// </summary>
    internal static async Task EnsureNotSettledAsync(this ErpDbContext db, string kind, Guid documentId, CancellationToken ct)
    {
        var t = await db.BankAllocations.AsNoTracking().Of(kind, documentId).Where(a => a.BankTransaction!.Status == DocStatus.Submitted)
            .Select(a => new { a.BankTransaction!.Kind, a.BankTransaction.Number }).FirstOrDefaultAsync(ct);
        if (t is not null)
            throw new DomainException($"{t.Kind} {t.Number} is set against this document: cancel it, or take the document off it, first.");
    }
}
