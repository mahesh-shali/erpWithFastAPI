using Erp.Api.Data;
using Erp.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

/// <summary>What the stock was worth at the end of a day, at cost.</summary>
/// <param name="Stores">In the stores, as in the stock ledger.</param>
/// <param name="Dispatched">Sent on delivery challans and not invoiced yet: no sale so far, so still the organization's.</param>
/// <param name="Processing">Own material at subcontractors.</param>
/// <param name="BilledNotStored">Accepted and billed by the vendor, not credited to a store yet.</param>
/// <param name="ReceivedNotBilled">In the stores, but the vendor's bill isn't booked yet: owed.</param>
/// <param name="PutIn">Put in without a purchase since the beginning (opening stock, stock receipts, upward corrections): brought in by the owner, not earned.</param>
/// <param name="OrdersOut">Sent out on Sales Orders since the beginning; those book no sale.</param>
public sealed record StockValue(decimal Stores, decimal Dispatched, decimal Processing, decimal BilledNotStored, decimal ReceivedNotBilled, decimal PutIn, decimal OrdersOut)
{
    public decimal Total => Stores + Dispatched + Processing + BilledNotStored;
    /// <summary>What the stock adds to the profit of all the time before: its value less what isn't earned.</summary>
    public decimal Earned => Total - ReceivedNotBilled - PutIn;
}

/// <summary>
/// The value of the stock on any day, for the profit and loss and the balance sheet. Worked out from the stock ledger and the submitted documents.
/// A cancelled document counts on no day, as in <see cref="AccountingBooks"/>: its reversal is moved back to the day it was posted.
/// </summary>
public static class StockValues
{
    public static async Task<Func<DateOnly, StockValue>> LoadAsync(ErpDbContext db, CancellationToken ct)
    {
        // Opening stock and corrections belong to an item, not to a document that can be cancelled: each keeps its own day.
        string[] byHand = [VoucherType.Opening, VoucherType.ProductAdjustment];
        var documents = await db.StockLedger.AsNoTracking().Where(l => !byHand.Contains(l.VoucherType))
            .GroupBy(l => new { l.VoucherType, l.VoucherId })
            .Select(g => new { g.Key.VoucherType, Date = g.Min(l => l.PostingDate), Value = g.Sum(l => l.ValueChange) }).ToListAsync(ct);
        var corrections = await db.StockLedger.AsNoTracking().Where(l => byHand.Contains(l.VoucherType))
            .GroupBy(l => new { l.PostingDate, In = l.ValueChange > 0 })
            .Select(g => new { g.Key.PostingDate, Value = g.Sum(l => l.ValueChange) }).ToListAsync(ct);
        var posted = documents.Select(d => (d.VoucherType, d.Date, d.Value)).Concat(corrections.Select(c => (VoucherType: VoucherType.ProductAdjustment, Date: c.PostingDate, c.Value))).ToList();

        var sent = await (from l in db.DeliveryChallanLines.AsNoTracking()
                          join c in db.DeliveryChallans on l.DeliveryChallanId equals c.Id
                          where c.Status == DocStatus.Submitted
                          select new { l.Id, Date = c.ChallanDate, l.Quantity, Rate = l.CostRate }).ToListAsync(ct);
        var invoiced = (await (from l in db.SalesInvoiceLines.AsNoTracking()
                               join i in db.SalesInvoices on l.SalesInvoiceId equals i.Id
                               where i.Status == DocStatus.Submitted && l.DeliveryChallanLineId != null
                               select new { Line = l.DeliveryChallanLineId!.Value, Date = i.InvoiceDate, l.Quantity }).ToListAsync(ct)).ToLookup(x => x.Line);

        var material = await (from l in db.SubcontractChallanLines.AsNoTracking()
                              join c in db.SubcontractChallans on l.SubcontractChallanId equals c.Id
                              where c.Status == DocStatus.Submitted
                              select new { Line = l.PurchaseOrderLineId, Date = c.ChallanDate, l.Amount }).ToListAsync(ct);
        var credited = await (from l in db.StoreCreditNoteLines.AsNoTracking()
                              join s in db.StoreCreditNotes on l.StoreCreditNoteId equals s.Id
                              join g in db.GoodsReceiptLines on l.GoodsReceiptLineId equals g.Id
                              where s.Status == DocStatus.Submitted
                              select new { g.Id, g.PurchaseOrderLineId, Date = s.ScnDate, l.Quantity }).ToListAsync(ct);
        var billed = await (from l in db.PurchaseBillLines.AsNoTracking()
                            join b in db.PurchaseBills on l.PurchaseBillId equals b.Id
                            where b.Status == DocStatus.Submitted
                            select new { Id = l.GoodsReceiptLineId, l.PurchaseOrderLineId, Date = b.BillDate, l.Quantity }).ToListAsync(ct);
        var rejected = await (from l in db.GoodsReceiptLines.AsNoTracking()
                              join g in db.GoodsReceipts on l.GoodsReceiptId equals g.Id
                              where g.Status == DocStatus.Submitted && l.RejectedQty > 0
                              select new { Line = l.PurchaseOrderLineId, Date = g.GrnDate, Quantity = l.RejectedQty }).ToListAsync(ct);
        var orderLines = await (from l in db.PurchaseOrderLines.AsNoTracking()
                                join p in db.PurchaseOrders on l.PurchaseOrderId equals p.Id
                                select new { l.Id, l.Quantity, l.Amount, Closed = p.Status == PurchaseOrderStatus.ShortClosed }).ToDictionaryAsync(x => x.Id, ct);

        // Per goods receipt line, +: in a store, −: billed.
        var receipts = credited.Select(c => (c.Id, c.PurchaseOrderLineId, c.Date, c.Quantity)).Concat(billed.Select(b => (b.Id, b.PurchaseOrderLineId, b.Date, Quantity: -b.Quantity)))
            .GroupBy(x => (x.Id, x.PurchaseOrderLineId)).ToList();
        // Per P.O. line, what came back from a subcontractor, good or bad.
        var back = credited.Select(c => (Line: c.PurchaseOrderLineId, c.Date, c.Quantity)).Concat(rejected.Select(r => (r.Line, r.Date, r.Quantity))).ToLookup(x => x.Line);

        return date =>
        {
            var stock = posted.Where(p => p.Date <= date).ToList();
            var open = receipts.Select(g => Money.R2(g.Where(x => x.Date <= date).Sum(x => x.Quantity) * orderLines[g.Key.PurchaseOrderLineId].Amount / orderLines[g.Key.PurchaseOrderLineId].Quantity)).ToList();
            return new StockValue(
                stock.Sum(p => p.Value),
                sent.Where(s => s.Date <= date).Sum(s => Money.R2((s.Quantity - invoiced[s.Id].Where(i => i.Date <= date).Sum(i => i.Quantity)) * s.Rate)),
                material.Where(m => m.Date <= date && !orderLines[m.Line].Closed).GroupBy(m => m.Line).Sum(g =>
                {
                    var ordered = orderLines[g.Key].Quantity;   // a challan's value is spread over the ordered quantity, as in the store credit note's rate
                    return Money.R2(g.Sum(m => m.Amount) * Math.Max(0, ordered - back[g.Key].Where(b => b.Date <= date).Sum(b => b.Quantity)) / ordered);
                }),
                -open.Where(v => v < 0).Sum(),
                open.Where(v => v > 0).Sum(),
                stock.Where(p => p.Value > 0 && (p.VoucherType is VoucherType.ProductAdjustment or VoucherType.StockEntry)).Sum(p => p.Value),
                -stock.Where(p => p.VoucherType == VoucherType.SalesOrder).Sum(p => p.Value));
        };
    }
}
