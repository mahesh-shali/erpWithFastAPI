using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

/// <summary>Value of material sent out on submitted subcontract challans, per P.O. line.</summary>
public static class SubcontractMaterial
{
    /// <summary>Material value per ordered unit of each P.O. line (0 for lines nothing was sent for).</summary>
    public static async Task<Dictionary<Guid, decimal>> RatesAsync(ErpDbContext db, IReadOnlyCollection<Guid> poLineIds, CancellationToken ct)
    {
        if (poLineIds.Count == 0) return [];
        var sent = await db.SubcontractChallanLines.AsNoTracking()
            .Where(l => poLineIds.Contains(l.PurchaseOrderLineId)
                        && db.SubcontractChallans.Any(c => c.Id == l.SubcontractChallanId && c.Status == DocStatus.Submitted))
            .GroupBy(l => l.PurchaseOrderLineId).Select(g => new { g.Key, Value = g.Sum(l => l.Amount) })
            .ToDictionaryAsync(x => x.Key, x => x.Value, ct);
        var qty = await db.PurchaseOrderLines.AsNoTracking().Where(l => poLineIds.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, l => l.Quantity, ct);
        return poLineIds.Distinct().ToDictionary(id => id, id =>
            qty.GetValueOrDefault(id) is var q && q > 0 && sent.TryGetValue(id, out var v)
                ? Math.Round(v / q, 4, MidpointRounding.AwayFromZero) : 0m);
    }
}

public interface ISubcontractOrderService
{
    Task<PagedResult<SubcontractOrderSummaryDto>> ListAsync(bool openOnly, string? search, int page, int pageSize, CancellationToken ct);
    Task<SubcontractOrderDto> GetAsync(Guid id, CancellationToken ct);
}

/// <summary>Subcontract Orders: purchase orders of type Subcontract, with the material sent and what came back.</summary>
public sealed class SubcontractOrderService(ErpDbContext db) : ISubcontractOrderService
{
    public async Task<PagedResult<SubcontractOrderSummaryDto>> ListAsync(bool openOnly, string? search, int page, int pageSize,
        CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.PurchaseOrders.AsNoTracking().Where(p => p.PoType == PurchaseOrderType.Subcontract);
        if (openOnly) q = q.Where(p => p.ApprovalStatus == ApprovalStatus.Authorized && p.Status == PurchaseOrderStatus.Pending);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = $"%{search.Trim()}%";
            q = q.Where(p => EF.Functions.ILike(p.Number, like) || EF.Functions.ILike(p.Vendor!.Name, like));
        }
        var total = await q.LongCountAsync(ct);
        var items = await q.OrderByDescending(p => p.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new SubcontractOrderSummaryDto(p.Id, p.Number, p.Vendor!.Name, p.PoDate, p.DeliveryDate, p.Status, p.ApprovalStatus,
                p.Lines.Sum(l => l.Quantity), p.Lines.Sum(l => l.ReceivedQty),
                db.SubcontractChallans.Where(c => c.PurchaseOrderId == p.Id && c.Status == DocStatus.Submitted).Sum(c => c.TotalValue),
                db.SubcontractChallans.Count(c => c.PurchaseOrderId == p.Id && c.Status != DocStatus.Cancelled),
                p.ApprovalStatus == ApprovalStatus.Authorized && p.Status == PurchaseOrderStatus.Pending, p.CreatedAt))
            .ToListAsync(ct);
        return new PagedResult<SubcontractOrderSummaryDto>(items, page, pageSize, total);
    }

    public async Task<SubcontractOrderDto> GetAsync(Guid id, CancellationToken ct)
    {
        var po = await db.PurchaseOrders.AsNoTracking().Include(p => p.Vendor)
            .Include(p => p.Lines.OrderBy(l => l.LineNo)).ThenInclude(l => l.Product!).ThenInclude(p => p.Uom)
            .AsSplitQuery().FirstOrDefaultAsync(p => p.Id == id && p.PoType == PurchaseOrderType.Subcontract, ct)
            ?? throw new NotFoundException("Subcontract order not found.");
        var sent = await db.SubcontractChallanLines.AsNoTracking()
            .Where(l => db.SubcontractChallans.Any(c => c.Id == l.SubcontractChallanId && c.PurchaseOrderId == id && c.Status == DocStatus.Submitted))
            .GroupBy(l => new { l.PurchaseOrderLineId, l.ProductId, l.Product!.Sku, l.Product.Name, Uom = l.Product.Uom!.Code })
            .Select(g => new { g.Key, Qty = g.Sum(l => l.Quantity), Value = g.Sum(l => l.Amount) })
            .ToListAsync(ct);
        var challans = await db.SubcontractChallans.AsNoTracking().Where(c => c.PurchaseOrderId == id).OrderBy(c => c.CreatedAt)
            .Select(c => new DocumentLinkDto(c.Id, c.Number, c.Status, c.ChallanDate,
                c.Status == DocStatus.Draft ? c.Lines.Sum(l => l.Quantity) : c.TotalValue, c.Store!.Name))
            .ToListAsync(ct);
        var receipts = await db.GoodsReceipts.AsNoTracking().Where(g => g.PurchaseOrderId == id).OrderBy(g => g.CreatedAt)
            .Select(g => new DocumentLinkDto(g.Id, g.Number, g.Status, g.GrnDate, g.Lines.Sum(l => l.Quantity), g.InspectionStatus))
            .ToListAsync(ct);
        var lines = po.Lines.OrderBy(l => l.LineNo).Select(l =>
        {
            var materials = sent.Where(s => s.Key.PurchaseOrderLineId == l.Id).OrderBy(s => s.Key.Sku)
                .Select(s => new SubcontractMaterialDto(s.Key.ProductId, s.Key.Sku, s.Key.Name, s.Key.Uom, s.Qty, s.Value)).ToList();
            var value = materials.Sum(m => m.Value);
            return new SubcontractOrderLineDto(l.Id, l.LineNo, l.ProductId, l.Product!.Sku, l.Product.Name, l.Product.Uom?.Code, l.Quantity,
                l.Quantity == 0 ? 0 : Math.Round(l.Amount / l.Quantity, 4, MidpointRounding.AwayFromZero), l.ReceivedQty,
                Math.Max(0, l.Quantity - l.ReceivedQty), value,
                l.Quantity == 0 ? 0 : Math.Round(value / l.Quantity, 4, MidpointRounding.AwayFromZero), materials);
        }).ToList();
        return new SubcontractOrderDto(po.Id, po.Number, po.VendorId, po.Vendor!.Name, po.PoDate, po.DeliveryDate, po.Status,
            po.ApprovalStatus, po.GrandTotal, lines.Sum(l => l.MaterialValue),
            po.ApprovalStatus == ApprovalStatus.Authorized && po.Status == PurchaseOrderStatus.Pending, lines, challans, receipts);
    }
}

public interface ISubcontractChallanService
{
    Task<PagedResult<SubcontractChallanSummaryDto>> ListAsync(string? status, Guid? purchaseOrderId, string? search, int page, int pageSize,
        CancellationToken ct);
    Task<SubcontractChallanDto> GetAsync(Guid id, CancellationToken ct);
    Task<SubcontractChallanDto> CreateAsync(UpsertSubcontractChallanRequest req, CancellationToken ct);
    Task<SubcontractChallanDto> UpdateAsync(Guid id, UpsertSubcontractChallanRequest req, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<SubcontractChallanDto> SubmitAsync(Guid id, CancellationToken ct);
    Task<SubcontractChallanDto> CancelAsync(Guid id, CancellationToken ct);
}

/// <summary>
/// Subcontract Challan (ROADMAP.md Phase 1): material leaves a store for the vendor of an authorized, still pending
/// Subcontract P.O. Submit and cancel lock the challan, then the P.O. (same order as GRNs), so a challan can't slip past a
/// P.O. cancel, and cancel can see received_qty as the GRNs leave it.
/// </summary>
public sealed class SubcontractChallanService(ErpDbContext db, IStockPosting posting, ITenantContext tenant, TimeProvider clock)
    : ISubcontractChallanService
{
    private const string NumberPrefix = "SC";
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<PagedResult<SubcontractChallanSummaryDto>> ListAsync(string? status, Guid? purchaseOrderId, string? search,
        int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.SubcontractChallans.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(c => c.Status == status);
        if (purchaseOrderId is not null) q = q.Where(c => c.PurchaseOrderId == purchaseOrderId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = $"%{search.Trim()}%";
            q = q.Where(c => EF.Functions.ILike(c.Number, like) || EF.Functions.ILike(c.PurchaseOrder!.Number, like)
                             || EF.Functions.ILike(c.Vendor!.Name, like) || EF.Functions.ILike(c.Store!.Name, like));
        }
        var total = await q.LongCountAsync(ct);
        var items = await q.OrderByDescending(c => c.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(c => new SubcontractChallanSummaryDto(c.Id, c.Number, c.Status, c.ChallanDate, c.PurchaseOrder!.Number, c.Vendor!.Name,
                c.Store!.Name, c.Lines.Sum(l => l.Quantity), c.TotalValue, c.CreatedAt))
            .ToListAsync(ct);
        return new PagedResult<SubcontractChallanSummaryDto>(items, page, pageSize, total);
    }

    public async Task<SubcontractChallanDto> GetAsync(Guid id, CancellationToken ct)
    {
        var c = await db.SubcontractChallans.AsNoTracking().Include(x => x.PurchaseOrder).Include(x => x.Vendor).Include(x => x.Store)
            .Include(x => x.Lines.OrderBy(l => l.LineNo)).ThenInclude(l => l.Product!).ThenInclude(p => p.Uom)
            .AsSplitQuery().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Subcontract challan not found.");
        var poLineIds = c.Lines.Select(l => l.PurchaseOrderLineId).Distinct().ToList();
        var forItems = await db.PurchaseOrderLines.AsNoTracking().Where(l => poLineIds.Contains(l.Id))
            .Select(l => new { l.Id, l.Product!.Sku, l.Product.Name }).ToDictionaryAsync(l => l.Id, ct);
        var productIds = c.Lines.Select(l => l.ProductId).Distinct().ToList();
        var inStore = await db.StockBalances.AsNoTracking().Where(b => b.StoreId == c.StoreId && productIds.Contains(b.ProductId))
            .ToDictionaryAsync(b => b.ProductId, b => b.Quantity, ct);
        var createdBy = await db.Users.AsNoTracking().Where(u => u.Id == c.CreatedByUserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        return new SubcontractChallanDto(c.Id, c.Number, c.Status, c.PurchaseOrderId, c.PurchaseOrder!.Number, c.VendorId, c.Vendor!.Name,
            c.StoreId, c.Store!.Name, c.ChallanDate, c.VehicleNo, c.Remarks, c.Lines.Sum(l => l.Quantity), c.TotalValue, createdBy,
            c.CreatedAt, c.SubmittedAt, c.CancelledAt,
            c.Lines.OrderBy(l => l.LineNo).Select(l =>
            {
                var f = forItems.GetValueOrDefault(l.PurchaseOrderLineId);
                return new SubcontractChallanLineDto(l.Id, l.LineNo, l.PurchaseOrderLineId, f?.Sku ?? "", f?.Name ?? "", l.ProductId,
                    l.Product!.Sku, l.Product.Name, l.Product.Uom?.Code, l.Quantity, inStore.GetValueOrDefault(l.ProductId), l.Rate,
                    l.Amount, l.Remarks);
            }).ToList());
    }

    public async Task<SubcontractChallanDto> CreateAsync(UpsertSubcontractChallanRequest req, CancellationToken ct)
    {
        var po = await ValidateAsync(req, ct);
        var date = req.ChallanDate ?? Today;
        var id = await db.InTransactionAsync(async () =>
        {
            var c = new SubcontractChallan
            {
                Id = Guid.NewGuid(), Number = await posting.NextFyNumberAsync(NumberPrefix, date, ct),
                CreatedByUserId = tenant.UserId, Status = DocStatus.Draft,
            };
            Apply(c, req, po);
            db.SubcontractChallans.Add(c);
            await db.SaveChangesAsync(ct);
            return c.Id;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<SubcontractChallanDto> UpdateAsync(Guid id, UpsertSubcontractChallanRequest req, CancellationToken ct)
    {
        var po = await ValidateAsync(req, ct);
        await db.InTransactionAsync(async () =>
        {
            var c = await db.LockAsync<SubcontractChallan>("subcontract_challans", id, "Subcontract challan not found.", ct);
            if (c.Status != DocStatus.Draft) throw new DomainException($"A {c.Status.ToLowerInvariant()} challan can't be edited.");
            if (FinancialYear.StartYear(req.ChallanDate ?? Today) != FinancialYear.StartYear(c.ChallanDate))
                throw new DomainException($"The date must stay in financial year {FinancialYear.Label(c.ChallanDate)} (the number's year).");
            await db.SubcontractChallanLines.Where(l => l.SubcontractChallanId == id).ExecuteDeleteAsync(ct);
            Apply(c, req, po);
            foreach (var line in c.Lines) { line.SubcontractChallanId = id; db.SubcontractChallanLines.Add(line); }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct) =>
        await db.InTransactionAsync(async () =>
        {
            var c = await db.LockAsync<SubcontractChallan>("subcontract_challans", id, "Subcontract challan not found.", ct);
            if (c.Status != DocStatus.Draft) throw new DomainException("Only drafts can be deleted; cancel a submitted challan instead.");
            db.SubcontractChallans.Remove(c);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    public async Task<SubcontractChallanDto> SubmitAsync(Guid id, CancellationToken ct)
    {
        await posting.EnsureDefaultStoreAsync(ct);
        await db.InTransactionAsync(async () =>
        {
            var c = await db.LockAsync<SubcontractChallan>("subcontract_challans", id, "Subcontract challan not found.", ct);
            if (c.Status != DocStatus.Draft) throw new DomainException($"This challan is already {c.Status.ToLowerInvariant()}.");
            var po = await db.LockAsync<PurchaseOrder>("purchase_orders", c.PurchaseOrderId, "Purchase order not found.", ct);
            EnsureOpen(po);
            await EnsureStoreActiveAsync(c.StoreId, ct);
            var lines = await db.SubcontractChallanLines.Where(l => l.SubcontractChallanId == id).OrderBy(l => l.LineNo).ToListAsync(ct);
            // Out at the store's valuation rate; PostAsync refuses if the store hasn't enough.
            var posted = await posting.PostAsync(
                lines.Select(l => new StockMovement(l.ProductId, c.StoreId, -l.Quantity)).ToList(),
                new Voucher(VoucherType.SubcontractChallan, c.Id, c.Number, c.ChallanDate), ct);
            for (var i = 0; i < lines.Count; i++)
            {
                lines[i].Amount = Money.R2(-posted[i].ValueChange);
                lines[i].Rate = posted[i].Rate;
            }
            c.TotalValue = lines.Sum(l => l.Amount);
            c.Status = DocStatus.Submitted;
            c.SubmittedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<SubcontractChallanDto> CancelAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var c = await db.LockAsync<SubcontractChallan>("subcontract_challans", id, "Subcontract challan not found.", ct);
            if (c.Status != DocStatus.Submitted) throw new DomainException("Only submitted challans can be cancelled.");
            await db.LockAsync<PurchaseOrder>("purchase_orders", c.PurchaseOrderId, "Purchase order not found.", ct);
            // The material's value is already in the rate of processed goods received back: it can't come back on paper.
            var received = await db.PurchaseOrderLines.AsNoTracking()
                .Where(l => l.ReceivedQty > 0 && db.SubcontractChallanLines.Any(x => x.SubcontractChallanId == id && x.PurchaseOrderLineId == l.Id))
                .Select(l => l.Product!.Sku).FirstOrDefaultAsync(ct);
            if (received is not null)
                throw new DomainException($"{received} has already been received back against this material; cancel its GRN first.");
            var rows = await db.StockLedger.AsNoTracking()
                .Where(l => l.VoucherId == c.Id && l.VoucherType == VoucherType.SubcontractChallan && !l.IsReversal)
                .OrderByDescending(l => l.Id).ToListAsync(ct);
            await posting.PostAsync(rows.Select(r => new StockMovement(r.ProductId, r.StoreId, -r.QtyChange, r.Rate)).ToList(),
                new Voucher(VoucherType.SubcontractChallan, c.Id, c.Number, Today, IsReversal: true), ct);
            c.Status = DocStatus.Cancelled;
            c.CancelledAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    private static void EnsureOpen(PurchaseOrder po)
    {
        if (po.PoType != PurchaseOrderType.Subcontract) throw new DomainException($"{po.Number} is not a subcontract order.");
        if (po.ApprovalStatus != ApprovalStatus.Authorized) throw new DomainException($"{po.Number} isn't authorized yet.");
        if (po.Status != PurchaseOrderStatus.Pending) throw new DomainException($"{po.Number} is {po.Status.ToLowerInvariant()}.");
    }

    private async Task EnsureStoreActiveAsync(Guid storeId, CancellationToken ct)
    {
        var store = await db.Stores.AsNoTracking().FirstOrDefaultAsync(x => x.Id == storeId, ct) ?? throw new NotFoundException("Store not found.");
        if (!store.IsActive) throw new DomainException($"Store {store.Name} is inactive.");
    }

    private void Apply(SubcontractChallan c, UpsertSubcontractChallanRequest req, PurchaseOrder po)
    {
        c.PurchaseOrderId = po.Id;
        c.VendorId = po.VendorId;
        c.StoreId = req.StoreId;
        c.ChallanDate = req.ChallanDate ?? Today;
        c.VehicleNo = string.IsNullOrWhiteSpace(req.VehicleNo) ? null : req.VehicleNo.Trim().ToUpperInvariant();
        c.Remarks = string.IsNullOrWhiteSpace(req.Remarks) ? null : req.Remarks.Trim();
        c.Lines = req.Lines.Select((l, i) => new SubcontractChallanLine
        {
            LineNo = i + 1, PurchaseOrderLineId = l.PurchaseOrderLineId, ProductId = l.ProductId, Quantity = l.Quantity,
            Remarks = string.IsNullOrWhiteSpace(l.Remarks) ? null : l.Remarks.Trim(),
        }).ToList();
        c.TotalValue = 0;
    }

    /// <summary>Checks the request against the P.O. as it is now (submit checks the P.O. again under its lock).</summary>
    private async Task<PurchaseOrder> ValidateAsync(UpsertSubcontractChallanRequest req, CancellationToken ct)
    {
        if (req.Lines.Count == 0) throw new DomainException("Send at least one material.");
        if (req.Lines.GroupBy(l => (l.PurchaseOrderLineId, l.ProductId)).Any(g => g.Count() > 1))
            throw new DomainException("Each material can appear only once per order line.");
        var po = await db.PurchaseOrders.AsNoTracking().Include(p => p.Lines)
            .FirstOrDefaultAsync(p => p.Id == req.PurchaseOrderId, ct) ?? throw new NotFoundException("Purchase order not found.");
        EnsureOpen(po);
        await EnsureStoreActiveAsync(req.StoreId, ct);
        var date = req.ChallanDate ?? Today;
        if (date > Today) throw new DomainException("The date can't be in the future.");
        if (date < po.PoDate) throw new DomainException("The date can't be before the order date.");
        var poLines = po.Lines.Select(l => l.Id).ToHashSet();
        if (req.Lines.Any(l => !poLines.Contains(l.PurchaseOrderLineId))) throw new DomainException("A line doesn't belong to this order.");
        var productIds = req.Lines.Select(l => l.ProductId).Distinct().ToList();
        var products = await db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        foreach (var pid in productIds)
        {
            var p = products.GetValueOrDefault(pid) ?? throw new DomainException("Item not found.");
            if (!p.IsActive) throw new DomainException($"{p.Sku} is inactive.");
        }
        return po;
    }
}
