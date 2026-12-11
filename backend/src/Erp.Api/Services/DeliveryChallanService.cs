using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface IDeliveryChallanService
{
    /// <param name="toInvoice">Only submitted challans with something left to invoice.</param>
    Task<PagedResult<DeliveryChallanSummaryDto>> ListAsync(string? status, Guid? customerPoId, bool toInvoice, string? search,
        int page, int pageSize, CancellationToken ct);
    Task<DeliveryChallanDto> GetAsync(Guid id, CancellationToken ct);
    Task<DeliveryChallanDto> CreateAsync(UpsertDeliveryChallanRequest req, CancellationToken ct);
    Task<DeliveryChallanDto> UpdateAsync(Guid id, UpsertDeliveryChallanRequest req, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<DeliveryChallanDto> SubmitAsync(Guid id, CancellationToken ct);
    Task<DeliveryChallanDto> CancelAsync(Guid id, CancellationToken ct);
}

/// <summary>
/// Delivery Challan (ROADMAP.md Phase 2): goods of a confirmed Customer P.O. leave a store (Draft → Submitted posts the stock
/// out at the valuation rate and raises <c>customer_po_lines.dispatched_qty</c> → Cancelled reverses both). The tax invoice
/// follows from the challan without moving stock again. Submit and cancel lock the challan, then the P.O. (the P.O. lock is
/// what invoices take, so a challan's invoiced quantity only changes under it).
/// </summary>
public sealed class DeliveryChallanService(ErpDbContext db, IStockPosting posting, ITenantContext tenant, TimeProvider clock)
    : IDeliveryChallanService
{
    private const string NumberPrefix = "DC";
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<PagedResult<DeliveryChallanSummaryDto>> ListAsync(string? status, Guid? customerPoId, bool toInvoice, string? search,
        int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.DeliveryChallans.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(c => c.Status == status);
        if (customerPoId is not null) q = q.Where(c => c.CustomerPoId == customerPoId);
        if (toInvoice) q = q.Where(c => c.Status == DocStatus.Submitted && c.Lines.Any(l => l.InvoicedQty < l.Quantity));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = $"%{search.Trim()}%";
            q = q.Where(c => EF.Functions.ILike(c.Number, like) || EF.Functions.ILike(c.CustomerPo!.Number, like)
                             || EF.Functions.ILike(c.CustomerPo!.CustomerPoNo, like) || EF.Functions.ILike(c.Customer!.Name, like)
                             || (c.VehicleNo != null && EF.Functions.ILike(c.VehicleNo, like)));
        }
        var total = await q.LongCountAsync(ct);
        var items = await q.OrderByDescending(c => c.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(c => new DeliveryChallanSummaryDto(c.Id, c.Number, c.Status, c.ChallanDate, c.CustomerPo!.Number, c.Customer!.Name,
                c.Store!.Name, c.Lines.Sum(l => l.Quantity),
                c.Status == DocStatus.Submitted ? c.Lines.Sum(l => l.Quantity - l.InvoicedQty) : 0, c.TotalValue, c.CreatedAt))
            .ToListAsync(ct);
        return new PagedResult<DeliveryChallanSummaryDto>(items, page, pageSize, total);
    }

    public async Task<DeliveryChallanDto> GetAsync(Guid id, CancellationToken ct)
    {
        var c = await db.DeliveryChallans.AsNoTracking().Include(x => x.CustomerPo).Include(x => x.Customer).Include(x => x.Store)
            .Include(x => x.Lines.OrderBy(l => l.LineNo)).ThenInclude(l => l.Product!).ThenInclude(p => p.Uom)
            .AsSplitQuery().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Delivery challan not found.");
        var poLineIds = c.Lines.Select(l => l.CustomerPoLineId).ToList();
        var poLines = await db.CustomerPoLines.AsNoTracking().Where(l => poLineIds.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, ct);
        var productIds = c.Lines.Select(l => l.ProductId).Distinct().ToList();
        var inStore = await db.StockBalances.AsNoTracking().Where(b => b.StoreId == c.StoreId && productIds.Contains(b.ProductId))
            .ToDictionaryAsync(b => b.ProductId, b => b.Quantity, ct);
        var invoices = await db.SalesInvoices.AsNoTracking().Where(i => i.DeliveryChallanId == id).OrderBy(i => i.CreatedAt)
            .Select(i => new DocumentLinkDto(i.Id, i.Number, i.Status, i.InvoiceDate, i.GrandTotal, null)).ToListAsync(ct);
        var createdBy = await db.Users.AsNoTracking().Where(u => u.Id == c.CreatedByUserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        var submitted = c.Status == DocStatus.Submitted;
        var lines = c.Lines.OrderBy(l => l.LineNo).Select(l =>
        {
            var pl = poLines.GetValueOrDefault(l.CustomerPoLineId);
            return new DeliveryChallanLineDto(l.Id, l.LineNo, l.CustomerPoLineId, l.ProductId, l.Product!.Sku, l.Product.Name,
                l.Product.Uom?.Code, l.Product.HsnCode, l.Quantity, inStore.GetValueOrDefault(l.ProductId), l.CostRate, l.InvoicedQty,
                submitted ? l.Quantity - l.InvoicedQty : 0, pl?.Rate ?? 0, pl?.TaxRate ?? 0);
        }).ToList();
        return new DeliveryChallanDto(c.Id, c.Number, c.Status, c.CustomerPoId, c.CustomerPo!.Number, c.CustomerPo.CustomerPoNo,
            c.CustomerId, c.Customer!.Name, c.StoreId, c.Store!.Name, c.ChallanDate, c.VehicleNo, c.Transporter, c.ShippingAddress,
            c.Remarks, lines.Sum(l => l.Quantity), lines.Sum(l => l.ToInvoice), c.TotalValue, createdBy, c.CreatedAt, c.SubmittedAt,
            c.CancelledAt, lines, invoices);
    }

    public async Task<DeliveryChallanDto> CreateAsync(UpsertDeliveryChallanRequest req, CancellationToken ct)
    {
        await posting.EnsureDefaultStoreAsync(ct);
        var v = await ValidateAsync(req, ct);
        var date = req.ChallanDate ?? Today;
        var id = await db.InTransactionAsync(async () =>
        {
            var c = new DeliveryChallan
            {
                Id = Guid.NewGuid(), Number = await posting.NextFyNumberAsync(NumberPrefix, date, ct),
                CreatedByUserId = tenant.UserId, Status = DocStatus.Draft,
            };
            Apply(c, req, v);
            db.DeliveryChallans.Add(c);
            await db.SaveChangesAsync(ct);
            return c.Id;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<DeliveryChallanDto> UpdateAsync(Guid id, UpsertDeliveryChallanRequest req, CancellationToken ct)
    {
        var v = await ValidateAsync(req, ct);
        await db.InTransactionAsync(async () =>
        {
            var c = await db.LockAsync<DeliveryChallan>("delivery_challans", id, "Delivery challan not found.", ct);
            if (c.Status != DocStatus.Draft) throw new DomainException($"A {c.Status.ToLowerInvariant()} challan can't be edited.");
            if (FinancialYear.StartYear(req.ChallanDate ?? Today) != FinancialYear.StartYear(c.ChallanDate))
                throw new DomainException($"The date must stay in financial year {FinancialYear.Label(c.ChallanDate)} (the number's year).");
            await db.DeliveryChallanLines.Where(l => l.DeliveryChallanId == id).ExecuteDeleteAsync(ct);
            Apply(c, req, v);
            foreach (var line in c.Lines) { line.DeliveryChallanId = id; db.DeliveryChallanLines.Add(line); }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct) =>
        await db.InTransactionAsync(async () =>
        {
            var c = await db.LockAsync<DeliveryChallan>("delivery_challans", id, "Delivery challan not found.", ct);
            if (c.Status != DocStatus.Draft) throw new DomainException("Only drafts can be deleted; cancel a submitted challan instead.");
            db.DeliveryChallans.Remove(c);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    public async Task<DeliveryChallanDto> SubmitAsync(Guid id, CancellationToken ct)
    {
        await posting.EnsureDefaultStoreAsync(ct);
        await db.InTransactionAsync(async () =>
        {
            var c = await db.LockAsync<DeliveryChallan>("delivery_challans", id, "Delivery challan not found.", ct);
            if (c.Status != DocStatus.Draft) throw new DomainException($"This challan is already {c.Status.ToLowerInvariant()}.");
            var po = await db.LockAsync<CustomerPo>("customer_pos", c.CustomerPoId, "Customer P.O. not found.", ct);
            EnsureConfirmed(po);
            await EnsureStoreActiveAsync(c.StoreId, ct);
            var lines = await db.DeliveryChallanLines.Where(l => l.DeliveryChallanId == id).OrderBy(l => l.LineNo).ToListAsync(ct);
            var poLines = await db.CustomerPoLines.Where(l => l.CustomerPoId == po.Id).ToListAsync(ct);
            foreach (var l in lines)
            {
                var pl = poLines.Single(x => x.Id == l.CustomerPoLineId);
                var left = pl.Quantity - pl.DispatchedQty;
                if (l.Quantity > left)
                    throw new DomainException($"Line {l.LineNo}: only {left} left to dispatch on P.O. {po.Number} ({pl.DispatchedQty} of {pl.Quantity} dispatched).");
                pl.DispatchedQty += l.Quantity;
            }
            // Out at the store's valuation rate; PostAsync refuses if the store hasn't enough.
            var posted = await posting.PostAsync(lines.Select(l => new StockMovement(l.ProductId, c.StoreId, -l.Quantity)).ToList(),
                new Voucher(VoucherType.DeliveryChallan, c.Id, c.Number, c.ChallanDate), ct);
            for (var i = 0; i < lines.Count; i++) lines[i].CostRate = posted[i].Rate;
            c.TotalValue = Money.R2(posted.Sum(p => Math.Abs(p.ValueChange)));
            c.Status = DocStatus.Submitted;
            c.SubmittedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<DeliveryChallanDto> CancelAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var c = await db.LockAsync<DeliveryChallan>("delivery_challans", id, "Delivery challan not found.", ct);
            if (c.Status != DocStatus.Submitted) throw new DomainException("Only submitted challans can be cancelled.");
            await db.LockAsync<CustomerPo>("customer_pos", c.CustomerPoId, "Customer P.O. not found.", ct);
            // Invoices raise invoiced_qty under the P.O. lock, so this sees every submitted one.
            var lines = await db.DeliveryChallanLines.Where(l => l.DeliveryChallanId == id).ToListAsync(ct);
            if (lines.Any(l => l.InvoicedQty > 0))
                throw new DomainException("This challan has been invoiced. Cancel its invoices first.");
            if (await db.SalesInvoices.AnyAsync(i => i.DeliveryChallanId == id && i.Status == DocStatus.Draft, ct))
                throw new DomainException("A draft invoice is made from this challan. Delete it first.");
            var poLineIds = lines.Select(l => l.CustomerPoLineId).ToList();
            var poLines = await db.CustomerPoLines.Where(l => poLineIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
            foreach (var l in lines)
            {
                var pl = poLines[l.CustomerPoLineId];
                pl.DispatchedQty = Math.Max(pl.InvoicedQty, pl.DispatchedQty - l.Quantity);
            }
            var rows = await db.StockLedger.AsNoTracking()
                .Where(l => l.VoucherId == c.Id && l.VoucherType == VoucherType.DeliveryChallan && !l.IsReversal)
                .OrderByDescending(l => l.Id).ToListAsync(ct);
            await posting.PostAsync(rows.Select(r => new StockMovement(r.ProductId, r.StoreId, -r.QtyChange, r.Rate)).ToList(),
                new Voucher(VoucherType.DeliveryChallan, c.Id, c.Number, Today, IsReversal: true), ct);
            c.Status = DocStatus.Cancelled;
            c.CancelledAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    private static void EnsureConfirmed(CustomerPo po)
    {
        if (po.Status != CustomerPoStatus.Confirmed)
            throw new DomainException($"P.O. {po.Number} is {po.Status.ToLowerInvariant()}; only confirmed P.O.s can be dispatched.");
        CustomerPoRules.EnsureReleased(po);
    }

    private async Task EnsureStoreActiveAsync(Guid storeId, CancellationToken ct)
    {
        var store = await db.Stores.AsNoTracking().FirstOrDefaultAsync(x => x.Id == storeId, ct) ?? throw new NotFoundException("Store not found.");
        if (!store.IsActive) throw new DomainException($"Store {store.Name} is inactive.");
    }

    private sealed record Validated(CustomerPo Po, Dictionary<Guid, CustomerPoLine> PoLines);

    private void Apply(DeliveryChallan c, UpsertDeliveryChallanRequest req, Validated v)
    {
        c.CustomerPoId = v.Po.Id;
        c.CustomerId = v.Po.CustomerId;
        c.StoreId = req.StoreId;
        c.ChallanDate = req.ChallanDate ?? Today;
        c.VehicleNo = string.IsNullOrWhiteSpace(req.VehicleNo) ? null : req.VehicleNo.Trim().ToUpperInvariant();
        c.Transporter = string.IsNullOrWhiteSpace(req.Transporter) ? null : req.Transporter.Trim();
        c.ShippingAddress = string.IsNullOrWhiteSpace(req.ShippingAddress) ? null : req.ShippingAddress.Trim();
        c.Remarks = string.IsNullOrWhiteSpace(req.Remarks) ? null : req.Remarks.Trim();
        c.Lines = req.Lines.Select((l, i) => new DeliveryChallanLine
        {
            LineNo = i + 1, CustomerPoLineId = l.CustomerPoLineId, ProductId = v.PoLines[l.CustomerPoLineId].ProductId, Quantity = l.Quantity,
        }).ToList();
        c.TotalValue = 0;
    }

    /// <summary>Checks the request against the P.O. as it is now (submit checks again under the P.O. lock).</summary>
    private async Task<Validated> ValidateAsync(UpsertDeliveryChallanRequest req, CancellationToken ct)
    {
        if (req.Lines.Count == 0) throw new DomainException("Dispatch at least one item.");
        if (req.Lines.GroupBy(l => l.CustomerPoLineId).Any(g => g.Count() > 1)) throw new DomainException("Each P.O. line can appear only once.");
        var po = await db.CustomerPos.AsNoTracking().Include(p => p.Lines).ThenInclude(l => l.Product)
            .FirstOrDefaultAsync(p => p.Id == req.CustomerPoId, ct) ?? throw new NotFoundException("Customer P.O. not found.");
        EnsureConfirmed(po);
        await EnsureStoreActiveAsync(req.StoreId, ct);
        var date = req.ChallanDate ?? Today;
        if (date > Today) throw new DomainException("The date can't be in the future.");
        if (date < po.PoDate) throw new DomainException("The date can't be before the P.O. date.");
        var poLines = po.Lines.ToDictionary(l => l.Id);
        foreach (var l in req.Lines)
        {
            var pl = poLines.GetValueOrDefault(l.CustomerPoLineId) ?? throw new DomainException($"Every line must be a line of P.O. {po.Number}.");
            if (!pl.Product!.IsActive) throw new DomainException($"Item {pl.Product.Sku} is inactive.");
            if (l.Quantity > pl.Quantity - pl.DispatchedQty)
                throw new DomainException($"Only {pl.Quantity - pl.DispatchedQty} left to dispatch on P.O. line {pl.LineNo}.");
        }
        return new Validated(po, poLines);
    }
}
