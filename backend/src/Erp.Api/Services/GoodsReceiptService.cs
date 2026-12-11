using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface IGoodsReceiptService
{
    Task<PagedResult<GoodsReceiptSummaryDto>> ListAsync(string? status, Guid? purchaseOrderId, string? search, int page, int pageSize,
        CancellationToken ct, string? inspectionStatus = null);
    Task<GoodsReceiptDto> GetAsync(Guid id, CancellationToken ct);
    Task<GoodsReceiptDto> CreateAsync(UpsertGoodsReceiptRequest req, CancellationToken ct);
    Task<GoodsReceiptDto> UpdateAsync(Guid id, UpsertGoodsReceiptRequest req, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<GoodsReceiptDto> SubmitAsync(Guid id, CancellationToken ct);
    Task<GoodsReceiptDto> CancelAsync(Guid id, CancellationToken ct);
    /// <summary>Authorized, still pending purchase orders (the ones material can be received against).</summary>
    Task<IReadOnlyList<DocumentLinkDto>> OpenOrdersAsync(CancellationToken ct);
    /// <summary>Incoming inspection: accepted / rejected quantities for every line of a submitted GRN.</summary>
    Task<GoodsReceiptDto> RecordInspectionAsync(Guid id, RecordInspectionRequest req, CancellationToken ct);
}

/// <summary>
/// Goods Received Note (ROADMAP.md Phase 1): Draft → Submitted → Cancelled, against one authorized purchase order.
/// Submit and cancel lock the GRN, then the PO row, and change <c>purchase_order_lines.received_qty</c> in the same
/// transaction; the PO becomes Completed when every line is received and Pending again when a cancel re-opens it.
/// No stock moves: that is the Store Credit Note's job, after GRN Inspection.
/// Inspection is recorded on a submitted GRN (under the GRN lock) and can be redone until a Store Credit Note is raised;
/// a GRN with a live Store Credit Note can't be cancelled either.
/// </summary>
public sealed class GoodsReceiptService(ErpDbContext db, IStockPosting posting, ITenantContext tenant, TimeProvider clock)
    : IGoodsReceiptService
{
    private const string NumberPrefix = "GRN";
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<PagedResult<GoodsReceiptSummaryDto>> ListAsync(string? status, Guid? purchaseOrderId, string? search,
        int page, int pageSize, CancellationToken ct, string? inspectionStatus = null)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.GoodsReceipts.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(g => g.Status == status);
        if (!string.IsNullOrWhiteSpace(inspectionStatus)) q = q.Where(g => g.InspectionStatus == inspectionStatus);
        if (purchaseOrderId is not null) q = q.Where(g => g.PurchaseOrderId == purchaseOrderId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = $"%{search.Trim()}%";
            q = q.Where(g => EF.Functions.ILike(g.Number, like) || EF.Functions.ILike(g.PurchaseOrder!.Number, like)
                             || EF.Functions.ILike(g.Vendor!.Name, like) || EF.Functions.ILike(g.VendorDocNo!, like));
        }
        var total = await q.LongCountAsync(ct);
        var items = await q.OrderByDescending(g => g.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(g => new GoodsReceiptSummaryDto(g.Id, g.Number, g.Status, g.GrnDate, g.PurchaseOrder!.Number, g.Vendor!.Name,
                g.VendorDocNo, g.Lines.Count, g.Lines.Sum(l => l.Quantity), g.CreatedAt, g.InspectionStatus,
                g.Lines.Sum(l => l.AcceptedQty), g.Lines.Sum(l => l.RejectedQty)))
            .ToListAsync(ct);
        return new PagedResult<GoodsReceiptSummaryDto>(items, page, pageSize, total);
    }

    public async Task<GoodsReceiptDto> GetAsync(Guid id, CancellationToken ct)
    {
        var g = await db.GoodsReceipts.AsNoTracking().Include(x => x.PurchaseOrder).Include(x => x.Vendor)
            .Include(x => x.Lines.OrderBy(l => l.LineNo)).ThenInclude(l => l.Product!).ThenInclude(p => p.Uom)
            .AsSplitQuery().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Goods received note not found.");
        var lineIds = g.Lines.Select(l => l.PurchaseOrderLineId).ToList();
        var poLines = await db.PurchaseOrderLines.AsNoTracking().Where(l => lineIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
        var userIds = new[] { g.CreatedByUserId, g.InspectedByUserId ?? Guid.Empty };
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var creditNotes = await db.StoreCreditNotes.AsNoTracking().Where(s => s.GoodsReceiptId == id)
            .OrderBy(s => s.CreatedAt)
            .Select(s => new DocumentLinkDto(s.Id, s.Number, s.Status, s.ScnDate, s.TotalValue, s.Store!.Name))
            .ToListAsync(ct);
        var bills = await db.PurchaseBills.AsNoTracking().Where(b => b.Lines.Any(l => l.GoodsReceiptId == id))
            .OrderBy(b => b.CreatedAt)
            .Select(b => new DocumentLinkDto(b.Id, b.Number, b.Status, b.BillDate, b.GrandTotal, b.VendorInvoiceNo))
            .ToListAsync(ct);
        var debitNotes = await db.DebitNotes.AsNoTracking().Where(d => d.Lines.Any(l => l.SourceDocumentId == id && l.GoodsReceiptLineId != null))
            .OrderBy(d => d.CreatedAt)
            .Select(d => new DocumentLinkDto(d.Id, d.Number, d.Status, d.NoteDate, d.GrandTotal, d.Reason))
            .ToListAsync(ct);
        return new GoodsReceiptDto(g.Id, g.Number, g.Status, g.PurchaseOrderId, g.PurchaseOrder!.Number, g.PurchaseOrder.PoType,
            g.VendorId, g.Vendor!.Name, g.GrnDate, g.VendorDocNo, g.VendorDocDate, g.VehicleNo, g.Remarks, g.Lines.Sum(l => l.Quantity),
            names.GetValueOrDefault(g.CreatedByUserId), g.CreatedAt, g.SubmittedAt, g.CancelledAt,
            g.InspectionStatus, g.InspectedByUserId is { } by ? names.GetValueOrDefault(by) : null, g.InspectedAt, g.InspectionRemarks,
            g.Lines.OrderBy(l => l.LineNo).Select(l =>
            {
                var pl = poLines.GetValueOrDefault(l.PurchaseOrderLineId);
                return new GoodsReceiptLineDto(l.Id, l.LineNo, l.PurchaseOrderLineId, l.ProductId, l.Product!.Sku, l.Product.Name,
                    l.Product.Uom?.Code, pl?.Quantity ?? 0, pl?.ReceivedQty ?? 0, Math.Max(0, (pl?.Quantity ?? 0) - (pl?.ReceivedQty ?? 0)),
                    l.Quantity, l.Remarks, l.AcceptedQty, l.RejectedQty, l.RejectionReason, l.CreditedQty, l.BilledQty, l.ReturnedQty);
            }).ToList(), creditNotes, bills, debitNotes);
    }

    public async Task<IReadOnlyList<DocumentLinkDto>> OpenOrdersAsync(CancellationToken ct) =>
        await db.PurchaseOrders.AsNoTracking()
            .Where(p => p.ApprovalStatus == ApprovalStatus.Authorized && p.Status == PurchaseOrderStatus.Pending)
            .OrderByDescending(p => p.PoDate).ThenByDescending(p => p.Number).Take(500)
            .Select(p => new DocumentLinkDto(p.Id, p.Number, p.Status, p.PoDate, p.GrandTotal, p.Vendor!.Name))
            .ToListAsync(ct);

    public async Task<GoodsReceiptDto> CreateAsync(UpsertGoodsReceiptRequest req, CancellationToken ct)
    {
        var po = await ValidateAsync(req, ct);
        var grnDate = req.GrnDate ?? Today;
        var id = await db.InTransactionAsync(async () =>
        {
            var g = new GoodsReceipt
            {
                Id = Guid.NewGuid(), Number = await posting.NextFyNumberAsync(NumberPrefix, grnDate, ct),
                CreatedByUserId = tenant.UserId, Status = DocStatus.Draft,
            };
            Apply(g, req, po);
            db.GoodsReceipts.Add(g);
            await db.SaveChangesAsync(ct);
            return g.Id;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<GoodsReceiptDto> UpdateAsync(Guid id, UpsertGoodsReceiptRequest req, CancellationToken ct)
    {
        var po = await ValidateAsync(req, ct);
        await db.InTransactionAsync(async () =>
        {
            var g = await db.LockAsync<GoodsReceipt>("goods_receipts", id, "Goods received note not found.", ct);
            if (g.Status != DocStatus.Draft) throw new DomainException($"A {g.Status.ToLowerInvariant()} GRN can't be edited.");
            if (FinancialYear.StartYear(req.GrnDate ?? Today) != FinancialYear.StartYear(g.GrnDate))
                throw new DomainException($"The GRN date must stay in financial year {FinancialYear.Label(g.GrnDate)} (the number's year).");
            await db.GoodsReceiptLines.Where(l => l.GoodsReceiptId == id).ExecuteDeleteAsync(ct);
            Apply(g, req, po);
            foreach (var line in g.Lines) { line.GoodsReceiptId = id; db.GoodsReceiptLines.Add(line); }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct) =>
        await db.InTransactionAsync(async () =>
        {
            var g = await db.LockAsync<GoodsReceipt>("goods_receipts", id, "Goods received note not found.", ct);
            if (g.Status != DocStatus.Draft) throw new DomainException("Only drafts can be deleted; cancel a submitted GRN instead.");
            db.GoodsReceipts.Remove(g);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    public async Task<GoodsReceiptDto> SubmitAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var g = await db.LockAsync<GoodsReceipt>("goods_receipts", id, "Goods received note not found.", ct);
            if (g.Status != DocStatus.Draft) throw new DomainException($"This GRN is already {g.Status.ToLowerInvariant()}.");
            var po = await db.LockAsync<PurchaseOrder>("purchase_orders", g.PurchaseOrderId, "Purchase order not found.", ct);
            EnsureReceivable(po);
            var lines = await db.GoodsReceiptLines.Where(l => l.GoodsReceiptId == id).OrderBy(l => l.LineNo).ToListAsync(ct);
            var poLines = await db.PurchaseOrderLines.Include(l => l.Product)
                .Where(l => l.PurchaseOrderId == po.Id).ToDictionaryAsync(l => l.Id, ct);
            foreach (var l in lines)
            {
                var pl = poLines.GetValueOrDefault(l.PurchaseOrderLineId)
                         ?? throw new DomainException("A line no longer belongs to the purchase order.");
                var left = pl.Quantity - pl.ReceivedQty;
                if (l.Quantity > left)
                    throw new DomainException($"Only {Math.Max(0, left)} more of {pl.Product!.Sku} can be received " +
                                              $"({pl.ReceivedQty} of {pl.Quantity} already in).");
                pl.ReceivedQty += l.Quantity;
            }
            if (poLines.Values.All(pl => pl.ReceivedQty >= pl.Quantity))
                (po.Status, po.ClosedAt) = (PurchaseOrderStatus.Completed, clock.GetUtcNow().UtcDateTime);
            g.Status = DocStatus.Submitted;
            g.SubmittedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<GoodsReceiptDto> CancelAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var g = await db.LockAsync<GoodsReceipt>("goods_receipts", id, "Goods received note not found.", ct);
            if (g.Status != DocStatus.Submitted) throw new DomainException("Only submitted GRNs can be cancelled.");
            await EnsureNoCreditNotesAsync(g, "cancelling the GRN", ct);
            var po = await db.LockAsync<PurchaseOrder>("purchase_orders", g.PurchaseOrderId, "Purchase order not found.", ct);
            var lines = await db.GoodsReceiptLines.Where(l => l.GoodsReceiptId == id).ToListAsync(ct);
            var ids = lines.Select(l => l.PurchaseOrderLineId).ToList();
            var poLines = await db.PurchaseOrderLines.Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
            foreach (var l in lines)
                if (poLines.TryGetValue(l.PurchaseOrderLineId, out var pl)) pl.ReceivedQty = Math.Max(0, pl.ReceivedQty - l.Quantity);
            // A completed order is open again; a short-closed one stays closed.
            if (po.Status == PurchaseOrderStatus.Completed) (po.Status, po.ClosedAt) = (PurchaseOrderStatus.Pending, null);
            g.Status = DocStatus.Cancelled;
            g.CancelledAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<GoodsReceiptDto> RecordInspectionAsync(Guid id, RecordInspectionRequest req, CancellationToken ct)
    {
        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        if (req.Lines.GroupBy(l => l.GoodsReceiptLineId).Any(x => x.Count() > 1)) throw new DomainException("Each GRN line can appear only once.");
        await db.InTransactionAsync(async () =>
        {
            var g = await db.LockAsync<GoodsReceipt>("goods_receipts", id, "Goods received note not found.", ct);
            if (g.Status != DocStatus.Submitted)
                throw new DomainException(g.Status == DocStatus.Draft ? "Submit the GRN before inspecting it." : "This GRN is cancelled.");
            await EnsureNoCreditNotesAsync(g, "inspecting it again", ct);
            var lines = await db.GoodsReceiptLines.Include(l => l.Product).Where(l => l.GoodsReceiptId == id).ToListAsync(ct);
            var results = req.Lines.ToDictionary(l => l.GoodsReceiptLineId);
            if (results.Keys.Any(k => lines.All(l => l.Id != k))) throw new DomainException("A line doesn't belong to this GRN.");
            foreach (var l in lines)
            {
                var r = results.GetValueOrDefault(l.Id) ?? throw new DomainException($"Give the result for {l.Product!.Sku}.");
                if (r.AcceptedQty + r.RejectedQty != l.Quantity)
                    throw new DomainException($"{l.Product!.Sku}: accepted + rejected must equal the {l.Quantity} received.");
                var reason = Clean(r.RejectionReason);
                if (r.RejectedQty > 0 && reason is null) throw new DomainException($"{l.Product!.Sku}: give the reason for the rejection.");
                (l.AcceptedQty, l.RejectedQty, l.RejectionReason) = (r.AcceptedQty, r.RejectedQty, r.RejectedQty > 0 ? reason : null);
            }
            g.InspectionStatus = InspectionStatus.Inspected;
            g.InspectedByUserId = tenant.UserId;
            g.InspectedAt = clock.GetUtcNow().UtcDateTime;
            g.InspectionRemarks = Clean(req.Remarks);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    /// <summary>
    /// Refuses while a draft or submitted Store Credit Note, Purchase Bill or Rejection debit note is raised against the GRN
    /// (call under the GRN lock). All of them work from the inspected quantities.
    /// </summary>
    private async Task EnsureNoCreditNotesAsync(GoodsReceipt g, string action, CancellationToken ct)
    {
        var dn = await db.DebitNotes.AsNoTracking()
            .Where(d => d.Status != DocStatus.Cancelled && d.Lines.Any(l => l.SourceDocumentId == g.Id && l.GoodsReceiptLineId != null))
            .Select(d => new { d.Number, d.Status }).FirstOrDefaultAsync(ct);
        if (dn is not null)
            throw new DomainException($"Debit note {dn.Number} ({dn.Status.ToLowerInvariant()}) returns material of this GRN; " +
                                      $"{(dn.Status == DocStatus.Draft ? "delete" : "cancel")} it before {action}.");
        var bill = await db.PurchaseBills.AsNoTracking()
            .Where(b => b.Status != DocStatus.Cancelled && b.Lines.Any(l => l.GoodsReceiptId == g.Id))
            .Select(b => new { b.Number, b.Status }).FirstOrDefaultAsync(ct);
        if (bill is not null)
            throw new DomainException($"Purchase bill {bill.Number} ({bill.Status.ToLowerInvariant()}) includes this GRN; " +
                                      $"{(bill.Status == DocStatus.Draft ? "delete" : "cancel")} it before {action}.");
        var scn = await db.StoreCreditNotes.AsNoTracking()
            .Where(s => s.GoodsReceiptId == g.Id && s.Status != DocStatus.Cancelled)
            .Select(s => new { s.Number, s.Status }).FirstOrDefaultAsync(ct);
        if (scn is not null)
            throw new DomainException($"Store credit note {scn.Number} ({scn.Status.ToLowerInvariant()}) is raised against this GRN; " +
                                      $"{(scn.Status == DocStatus.Draft ? "delete" : "cancel")} it before {action}.");
    }

    private static void EnsureReceivable(PurchaseOrder po)
    {
        if (po.ApprovalStatus != ApprovalStatus.Authorized)
            throw new DomainException($"Purchase order {po.Number} is not authorized yet.");
        if (po.Status != PurchaseOrderStatus.Pending)
            throw new DomainException($"Purchase order {po.Number} is {po.Status.ToLowerInvariant()}; nothing more can be received.");
    }

    private void Apply(GoodsReceipt g, UpsertGoodsReceiptRequest req, PurchaseOrder po)
    {
        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        var productOf = po.Lines.ToDictionary(l => l.Id, l => l.ProductId);
        g.PurchaseOrderId = po.Id;
        g.VendorId = po.VendorId;
        g.GrnDate = req.GrnDate ?? Today;
        g.VendorDocNo = Clean(req.VendorDocNo);
        g.VendorDocDate = req.VendorDocDate;
        g.VehicleNo = Clean(req.VehicleNo)?.ToUpperInvariant();
        g.Remarks = Clean(req.Remarks);
        g.Lines = req.Lines.Select((l, i) => new GoodsReceiptLine
        {
            LineNo = i + 1, PurchaseOrderLineId = l.PurchaseOrderLineId, ProductId = productOf[l.PurchaseOrderLineId],
            Quantity = l.Quantity, Remarks = Clean(l.Remarks),
        }).ToList();
    }

    /// <summary>Checks the request against the PO as it is now (submit checks the quantities again under the lock).</summary>
    private async Task<PurchaseOrder> ValidateAsync(UpsertGoodsReceiptRequest req, CancellationToken ct)
    {
        if (req.Lines.Count == 0) throw new DomainException("Receive at least one item.");
        if (req.Lines.GroupBy(l => l.PurchaseOrderLineId).Any(g => g.Count() > 1)) throw new DomainException("Each order line can appear only once.");
        var po = await db.PurchaseOrders.AsNoTracking().Include(p => p.Lines).ThenInclude(l => l.Product)
            .FirstOrDefaultAsync(p => p.Id == req.PurchaseOrderId, ct) ?? throw new NotFoundException("Purchase order not found.");
        EnsureReceivable(po);
        var grnDate = req.GrnDate ?? Today;
        if (grnDate > Today) throw new DomainException("GRN date can't be in the future.");
        if (grnDate < po.PoDate) throw new DomainException("GRN date can't be before the purchase order date.");
        if (req.VendorDocDate is { } vd && vd > grnDate) throw new DomainException("The vendor's document can't be dated after the GRN.");
        var byId = po.Lines.ToDictionary(l => l.Id);
        foreach (var l in req.Lines)
        {
            var pl = byId.GetValueOrDefault(l.PurchaseOrderLineId) ?? throw new DomainException("A line doesn't belong to this purchase order.");
            if (l.Quantity > pl.Quantity - pl.ReceivedQty)
                throw new DomainException($"Only {Math.Max(0, pl.Quantity - pl.ReceivedQty)} more of {pl.Product!.Sku} are pending on the order.");
        }
        return po;
    }
}
