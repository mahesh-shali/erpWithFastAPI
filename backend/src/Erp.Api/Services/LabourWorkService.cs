using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

// Labour work (job work on customer material, ROADMAP.md Phase 2): Labour Work Order ("GRN cum DC") → Labour Delivery Challan
// → Labour Invoice. Nothing here touches the stock ledger (the material is the customer's; see LabourWorkOrder). Lock order is
// always invoice, then challan, then order, so the three documents can't deadlock.

public interface ILabourWorkOrderService
{
    Task<PagedResult<LabourWorkOrderSummaryDto>> ListAsync(string? status, Guid? customerId, string? search, int page, int pageSize, CancellationToken ct);
    Task<LabourWorkOrderDto> GetAsync(Guid id, CancellationToken ct);
    Task<LabourWorkOrderDto> CreateAsync(UpsertLabourWorkOrderRequest req, CancellationToken ct);
    Task<LabourWorkOrderDto> UpdateAsync(Guid id, UpsertLabourWorkOrderRequest req, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<LabourWorkOrderDto> SubmitAsync(Guid id, CancellationToken ct);
    Task<LabourWorkOrderDto> CancelAsync(Guid id, CancellationToken ct);
}

public sealed class LabourWorkOrderService(ErpDbContext db, IStockPosting posting, ITenantContext tenant, TimeProvider clock) : ILabourWorkOrderService
{
    private const string NumberPrefix = "LW";
    private DateOnly Today => clock.BusinessDate();

    public async Task<PagedResult<LabourWorkOrderSummaryDto>> ListAsync(string? status, Guid? customerId, string? search, int page, int pageSize,
        CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.LabourWorkOrders.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(o => o.Status == status);
        if (customerId is not null) q = q.Where(o => o.CustomerId == customerId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = $"%{search.Trim()}%";
            q = q.Where(o => EF.Functions.ILike(o.Number, like) || EF.Functions.ILike(o.Customer!.Name, like) || EF.Functions.ILike(o.CustomerDcNo, like));
        }
        var total = await q.LongCountAsync(ct);
        var items = await q.OrderByDescending(o => o.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(o => new LabourWorkOrderSummaryDto(o.Id, o.Number, o.Status, o.ReceivedDate, o.Customer!.Name, o.CustomerDcNo,
                o.Lines.Sum(l => l.Quantity), o.Lines.Sum(l => l.ReturnedQty), o.CreatedAt))
            .ToListAsync(ct);
        return new PagedResult<LabourWorkOrderSummaryDto>(items, page, pageSize, total);
    }

    public async Task<LabourWorkOrderDto> GetAsync(Guid id, CancellationToken ct)
    {
        var o = await db.LabourWorkOrders.AsNoTracking().Include(x => x.Customer).Include(x => x.Store)
            .Include(x => x.Lines.OrderBy(l => l.LineNo)).ThenInclude(l => l.Product!).ThenInclude(p => p.Uom)
            .AsSplitQuery().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Labour work order not found.");
        var challans = await db.LabourChallans.AsNoTracking().Where(c => c.LabourWorkOrderId == id).OrderBy(c => c.CreatedAt)
            .Select(c => new DocumentLinkDto(c.Id, c.Number, c.Status, c.ChallanDate, 0, c.Lines.Sum(l => l.Quantity) + " returned")).ToListAsync(ct);
        var invoices = await db.LabourInvoices.AsNoTracking().Where(i => i.LabourChallan!.LabourWorkOrderId == id).OrderBy(i => i.CreatedAt)
            .Select(i => new DocumentLinkDto(i.Id, i.Number, i.Status, i.InvoiceDate, i.GrandTotal, i.LabourChallan!.Number)).ToListAsync(ct);
        var createdBy = await db.Users.AsNoTracking().Where(u => u.Id == o.CreatedByUserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        return new LabourWorkOrderDto(o.Id, o.Number, o.Status, o.CustomerId, o.Customer!.Name, o.ReceivedDate, o.CustomerDcNo, o.CustomerDcDate,
            o.CustomerPoRef, o.StoreId, o.Store!.Name, o.Remarks, createdBy, o.CreatedAt, o.SubmittedAt, o.CompletedAt, o.CancelledAt,
            o.Lines.OrderBy(l => l.LineNo).Select(l => new LabourWorkOrderLineDto(l.Id, l.LineNo, l.ProductId, l.Product!.Sku, l.Product.Name,
                l.Product.Uom?.Code, l.Process, l.Quantity, l.Rate, l.TaxRate, l.SacCode, l.ReturnedQty, l.Quantity - l.ReturnedQty)).ToList(),
            challans, invoices);
    }

    public async Task<LabourWorkOrderDto> CreateAsync(UpsertLabourWorkOrderRequest req, CancellationToken ct)
    {
        await ValidateAsync(req, ct);
        var date = req.ReceivedDate ?? Today;
        var id = await db.InTransactionAsync(async () =>
        {
            var o = new LabourWorkOrder
            {
                Id = Guid.NewGuid(), Number = await posting.NextFyNumberAsync(NumberPrefix, date, ct), CreatedByUserId = tenant.UserId,
                Status = LabourStatus.Draft,
            };
            Apply(o, req, req.StoreId ?? await posting.EnsureDefaultStoreAsync(ct));
            db.LabourWorkOrders.Add(o);
            await db.SaveChangesAsync(ct);
            return o.Id;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<LabourWorkOrderDto> UpdateAsync(Guid id, UpsertLabourWorkOrderRequest req, CancellationToken ct)
    {
        await ValidateAsync(req, ct);
        await db.InTransactionAsync(async () =>
        {
            var o = await db.LockAsync<LabourWorkOrder>("labour_work_orders", id, "Labour work order not found.", ct);
            if (o.Status != LabourStatus.Draft) throw new DomainException("Only a draft labour work order can be edited.");
            if (FinancialYear.StartYear(req.ReceivedDate ?? Today) != FinancialYear.StartYear(o.ReceivedDate))
                throw new DomainException($"The date must stay in financial year {FinancialYear.Label(o.ReceivedDate)} (the number's year).");
            var storeId = req.StoreId ?? await posting.EnsureDefaultStoreAsync(ct);
            await db.LabourWorkOrderLines.Where(l => l.LabourWorkOrderId == id).ExecuteDeleteAsync(ct);
            Apply(o, req, storeId);
            foreach (var line in o.Lines) { line.LabourWorkOrderId = id; db.LabourWorkOrderLines.Add(line); }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct) =>
        await db.InTransactionAsync(async () =>
        {
            var o = await db.LockAsync<LabourWorkOrder>("labour_work_orders", id, "Labour work order not found.", ct);
            if (o.Status != LabourStatus.Draft) throw new DomainException("Only drafts can be deleted; cancel a received labour work order instead.");
            db.LabourWorkOrders.Remove(o);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    public async Task<LabourWorkOrderDto> SubmitAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var o = await db.LockAsync<LabourWorkOrder>("labour_work_orders", id, "Labour work order not found.", ct);
            if (o.Status != LabourStatus.Draft) throw new DomainException($"This labour work order is already {o.Status.ToLowerInvariant()}.");
            o.Status = LabourStatus.Submitted;
            o.SubmittedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<LabourWorkOrderDto> CancelAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var o = await db.LockAsync<LabourWorkOrder>("labour_work_orders", id, "Labour work order not found.", ct);
            if (o.Status != LabourStatus.Submitted) throw new DomainException("Only a received labour work order with nothing returned can be cancelled.");
            var live = await db.LabourChallans.AsNoTracking().Where(c => c.LabourWorkOrderId == id && c.Status != DocStatus.Cancelled)
                .Select(c => c.Number).FirstOrDefaultAsync(ct);
            if (live is not null) throw new DomainException($"Labour delivery challan {live} returns its material: cancel or delete it first.");
            o.Status = LabourStatus.Cancelled;
            o.CancelledAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    private void Apply(LabourWorkOrder o, UpsertLabourWorkOrderRequest req, Guid storeId)
    {
        o.CustomerId = req.CustomerId;
        o.ReceivedDate = req.ReceivedDate ?? Today;
        o.CustomerDcNo = req.CustomerDcNo.Trim();
        o.CustomerDcDate = req.CustomerDcDate;
        o.CustomerPoRef = string.IsNullOrWhiteSpace(req.CustomerPoRef) ? null : req.CustomerPoRef.Trim();
        o.StoreId = storeId;
        o.Remarks = string.IsNullOrWhiteSpace(req.Remarks) ? null : req.Remarks.Trim();
        o.Lines = req.Lines.Select((l, i) => new LabourWorkOrderLine
        {
            LineNo = i + 1, ProductId = l.ProductId, Process = l.Process.Trim(), Quantity = l.Quantity, Rate = Money.R2(l.Rate), TaxRate = l.TaxRate,
            SacCode = string.IsNullOrWhiteSpace(l.SacCode) ? null : l.SacCode.Trim(),
        }).ToList();
    }

    private async Task ValidateAsync(UpsertLabourWorkOrderRequest req, CancellationToken ct)
    {
        if (req.Lines.Count == 0) throw new DomainException("Add at least one item.");
        if (string.IsNullOrWhiteSpace(req.CustomerDcNo)) throw new DomainException("Enter the customer's delivery challan number.");
        if (!await db.Customers.AnyAsync(c => c.Id == req.CustomerId, ct)) throw new NotFoundException("Customer not found.");
        var date = req.ReceivedDate ?? Today;
        if (date > Today) throw new DomainException("The received date can't be in the future.");
        if (req.CustomerDcDate is { } dc && dc > date) throw new DomainException("The customer's challan can't be dated after the material arrived.");
        if (req.StoreId is { } sid && !await db.Stores.AnyAsync(s => s.Id == sid && s.IsActive, ct))
            throw new DomainException("Choose an active store for the customer's material.");
        var ids = req.Lines.Select(l => l.ProductId).Distinct().ToList();
        if (await db.Products.CountAsync(p => ids.Contains(p.Id), ct) != ids.Count) throw new DomainException("An item doesn't exist.");
        if (req.Lines.Any(l => string.IsNullOrWhiteSpace(l.Process))) throw new DomainException("Describe the work on every line.");
    }
}

public interface ILabourChallanService
{
    Task<PagedResult<LabourChallanSummaryDto>> ListAsync(string? status, Guid? labourWorkOrderId, bool toInvoice, string? search, int page,
        int pageSize, CancellationToken ct);
    Task<LabourChallanDto> GetAsync(Guid id, CancellationToken ct);
    Task<LabourChallanDto> CreateAsync(UpsertLabourChallanRequest req, CancellationToken ct);
    Task<LabourChallanDto> UpdateAsync(Guid id, UpsertLabourChallanRequest req, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<LabourChallanDto> SubmitAsync(Guid id, CancellationToken ct);
    Task<LabourChallanDto> CancelAsync(Guid id, CancellationToken ct);
}

public sealed class LabourChallanService(ErpDbContext db, IStockPosting posting, ITenantContext tenant, TimeProvider clock) : ILabourChallanService
{
    private const string NumberPrefix = "LDC";
    private DateOnly Today => clock.BusinessDate();

    public async Task<PagedResult<LabourChallanSummaryDto>> ListAsync(string? status, Guid? labourWorkOrderId, bool toInvoice, string? search,
        int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.LabourChallans.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(c => c.Status == status);
        if (labourWorkOrderId is not null) q = q.Where(c => c.LabourWorkOrderId == labourWorkOrderId);
        if (toInvoice) q = q.Where(c => c.Status == DocStatus.Submitted && c.Lines.Any(l => l.Quantity > l.InvoicedQty));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = $"%{search.Trim()}%";
            q = q.Where(c => EF.Functions.ILike(c.Number, like) || EF.Functions.ILike(c.Customer!.Name, like)
                             || EF.Functions.ILike(c.LabourWorkOrder!.Number, like));
        }
        var total = await q.LongCountAsync(ct);
        var items = await q.OrderByDescending(c => c.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(c => new LabourChallanSummaryDto(c.Id, c.Number, c.Status, c.ChallanDate, c.Customer!.Name, c.CustomerId,
                c.LabourWorkOrder!.Number, c.Lines.Sum(l => l.Quantity), c.Lines.Sum(l => l.Quantity - l.InvoicedQty), c.CreatedAt))
            .ToListAsync(ct);
        return new PagedResult<LabourChallanSummaryDto>(items, page, pageSize, total);
    }

    public async Task<LabourChallanDto> GetAsync(Guid id, CancellationToken ct)
    {
        var c = await db.LabourChallans.AsNoTracking().Include(x => x.Customer).Include(x => x.LabourWorkOrder)
            .Include(x => x.Lines.OrderBy(l => l.LineNo)).ThenInclude(l => l.Product!).ThenInclude(p => p.Uom)
            .AsSplitQuery().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Labour delivery challan not found.");
        var orderLineIds = c.Lines.Select(l => l.LabourWorkOrderLineId).ToList();
        var orderLines = await db.LabourWorkOrderLines.AsNoTracking().Where(l => orderLineIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
        var invoices = await db.LabourInvoices.AsNoTracking().Where(i => i.LabourChallanId == id).OrderBy(i => i.CreatedAt)
            .Select(i => new DocumentLinkDto(i.Id, i.Number, i.Status, i.InvoiceDate, i.GrandTotal, null)).ToListAsync(ct);
        var createdBy = await db.Users.AsNoTracking().Where(u => u.Id == c.CreatedByUserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        return new LabourChallanDto(c.Id, c.Number, c.Status, c.LabourWorkOrderId, c.LabourWorkOrder!.Number, c.LabourWorkOrder.CustomerDcNo,
            c.CustomerId, c.Customer!.Name, c.ChallanDate, c.VehicleNo, c.Remarks, createdBy, c.CreatedAt, c.SubmittedAt, c.CancelledAt,
            c.Lines.OrderBy(l => l.LineNo).Select(l =>
            {
                var ol = orderLines[l.LabourWorkOrderLineId];
                return new LabourChallanLineDto(l.Id, l.LineNo, l.LabourWorkOrderLineId, l.ProductId, l.Product!.Sku, l.Product.Name,
                    l.Product.Uom?.Code, ol.Process, l.Quantity, l.InvoicedQty, ol.Quantity - ol.ReturnedQty, ol.Rate, ol.TaxRate, ol.SacCode);
            }).ToList(), invoices);
    }

    public async Task<LabourChallanDto> CreateAsync(UpsertLabourChallanRequest req, CancellationToken ct)
    {
        var order = await ValidateAsync(req, ct);
        var date = req.ChallanDate ?? Today;
        var id = await db.InTransactionAsync(async () =>
        {
            var c = new LabourChallan
            {
                Id = Guid.NewGuid(), Number = await posting.NextFyNumberAsync(NumberPrefix, date, ct), CreatedByUserId = tenant.UserId,
                Status = DocStatus.Draft,
            };
            Apply(c, req, order);
            db.LabourChallans.Add(c);
            await db.SaveChangesAsync(ct);
            return c.Id;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<LabourChallanDto> UpdateAsync(Guid id, UpsertLabourChallanRequest req, CancellationToken ct)
    {
        var order = await ValidateAsync(req, ct);
        await db.InTransactionAsync(async () =>
        {
            var c = await db.LockAsync<LabourChallan>("labour_challans", id, "Labour delivery challan not found.", ct);
            if (c.Status != DocStatus.Draft) throw new DomainException($"A {c.Status.ToLowerInvariant()} challan can't be edited.");
            if (c.LabourWorkOrderId != req.LabourWorkOrderId) throw new DomainException("A challan stays with its labour work order; delete the draft instead.");
            if (FinancialYear.StartYear(req.ChallanDate ?? Today) != FinancialYear.StartYear(c.ChallanDate))
                throw new DomainException($"The date must stay in financial year {FinancialYear.Label(c.ChallanDate)} (the number's year).");
            await db.LabourChallanLines.Where(l => l.LabourChallanId == id).ExecuteDeleteAsync(ct);
            Apply(c, req, order);
            foreach (var line in c.Lines) { line.LabourChallanId = id; db.LabourChallanLines.Add(line); }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct) =>
        await db.InTransactionAsync(async () =>
        {
            var c = await db.LockAsync<LabourChallan>("labour_challans", id, "Labour delivery challan not found.", ct);
            if (c.Status != DocStatus.Draft) throw new DomainException("Only drafts can be deleted; cancel a submitted challan instead.");
            db.LabourChallans.Remove(c);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    public async Task<LabourChallanDto> SubmitAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var c = await db.LockAsync<LabourChallan>("labour_challans", id, "Labour delivery challan not found.", ct);
            if (c.Status != DocStatus.Draft) throw new DomainException($"This challan is already {c.Status.ToLowerInvariant()}.");
            var o = await db.LockAsync<LabourWorkOrder>("labour_work_orders", c.LabourWorkOrderId, "Labour work order not found.", ct);
            if (o.Status != LabourStatus.Submitted) throw new DomainException($"Labour work order {o.Number} is {o.Status.ToLowerInvariant()}.");
            var lines = await db.LabourChallanLines.AsNoTracking().Where(l => l.LabourChallanId == id).ToListAsync(ct);
            var orderLines = await db.LabourWorkOrderLines.Include(l => l.Product).Where(l => l.LabourWorkOrderId == o.Id).ToListAsync(ct);
            foreach (var l in lines)
            {
                var ol = orderLines.Single(x => x.Id == l.LabourWorkOrderLineId);
                var left = ol.Quantity - ol.ReturnedQty;
                if (l.Quantity > left)
                    throw new DomainException($"Only {left} of {ol.Product!.Sku} are still with us ({ol.ReturnedQty} of {ol.Quantity} already returned).");
                ol.ReturnedQty += l.Quantity;
            }
            if (orderLines.All(l => l.ReturnedQty >= l.Quantity))
            {
                o.Status = LabourStatus.Completed;
                o.CompletedAt = clock.GetUtcNow().UtcDateTime;
            }
            c.Status = DocStatus.Submitted;
            c.SubmittedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<LabourChallanDto> CancelAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var c = await db.LockAsync<LabourChallan>("labour_challans", id, "Labour delivery challan not found.", ct);
            if (c.Status != DocStatus.Submitted) throw new DomainException("Only submitted challans can be cancelled.");
            var live = await db.LabourInvoices.AsNoTracking().Where(i => i.LabourChallanId == id && i.Status != DocStatus.Cancelled)
                .Select(i => i.Number).FirstOrDefaultAsync(ct);
            if (live is not null) throw new DomainException($"Labour invoice {live} bills this challan: cancel or delete it first.");
            var o = await db.LockAsync<LabourWorkOrder>("labour_work_orders", c.LabourWorkOrderId, "Labour work order not found.", ct);
            var lines = await db.LabourChallanLines.AsNoTracking().Where(l => l.LabourChallanId == id).ToListAsync(ct);
            var orderLines = await db.LabourWorkOrderLines.Where(l => l.LabourWorkOrderId == o.Id).ToListAsync(ct);
            foreach (var l in lines)
            {
                var ol = orderLines.Single(x => x.Id == l.LabourWorkOrderLineId);
                ol.ReturnedQty = Math.Max(0, ol.ReturnedQty - l.Quantity);
            }
            if (o.Status == LabourStatus.Completed) { o.Status = LabourStatus.Submitted; o.CompletedAt = null; }
            c.Status = DocStatus.Cancelled;
            c.CancelledAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    private void Apply(LabourChallan c, UpsertLabourChallanRequest req, LabourWorkOrder order)
    {
        c.LabourWorkOrderId = order.Id;
        c.CustomerId = order.CustomerId;
        c.ChallanDate = req.ChallanDate ?? Today;
        c.VehicleNo = string.IsNullOrWhiteSpace(req.VehicleNo) ? null : req.VehicleNo.Trim();
        c.Remarks = string.IsNullOrWhiteSpace(req.Remarks) ? null : req.Remarks.Trim();
        var byId = order.Lines.ToDictionary(l => l.Id);
        c.Lines = req.Lines.Select((l, i) => new LabourChallanLine
        {
            LineNo = i + 1, LabourWorkOrderLineId = l.LabourWorkOrderLineId, ProductId = byId[l.LabourWorkOrderLineId].ProductId, Quantity = l.Quantity,
        }).ToList();
    }

    /// <summary>Checks the request against the order as it is now (submit checks again under the order lock).</summary>
    private async Task<LabourWorkOrder> ValidateAsync(UpsertLabourChallanRequest req, CancellationToken ct)
    {
        if (req.Lines.Count == 0) throw new DomainException("Add at least one line.");
        if (req.Lines.GroupBy(l => l.LabourWorkOrderLineId).Any(g => g.Count() > 1)) throw new DomainException("Each line can appear only once.");
        var o = await db.LabourWorkOrders.AsNoTracking().Include(x => x.Lines).ThenInclude(l => l.Product)
            .FirstOrDefaultAsync(x => x.Id == req.LabourWorkOrderId, ct) ?? throw new NotFoundException("Labour work order not found.");
        if (o.Status != LabourStatus.Submitted)
            throw new DomainException($"Labour work order {o.Number} is {(o.Status == LabourStatus.Draft ? "still a draft" : o.Status.ToLowerInvariant())}.");
        var date = req.ChallanDate ?? Today;
        if (date > Today) throw new DomainException("The date can't be in the future.");
        if (date < o.ReceivedDate) throw new DomainException($"The challan can't be dated before the material arrived ({o.ReceivedDate:dd MMM yyyy}).");
        foreach (var l in req.Lines)
        {
            var ol = o.Lines.FirstOrDefault(x => x.Id == l.LabourWorkOrderLineId) ?? throw new DomainException($"A line isn't on labour work order {o.Number}.");
            if (l.Quantity > ol.Quantity - ol.ReturnedQty)
                throw new DomainException($"Only {ol.Quantity - ol.ReturnedQty} of {ol.Product!.Sku} are still with us.");
        }
        return o;
    }
}

public interface ILabourInvoiceService
{
    Task<PagedResult<LabourInvoiceSummaryDto>> ListAsync(string? status, string? search, int page, int pageSize, CancellationToken ct);
    Task<LabourInvoiceDto> GetAsync(Guid id, CancellationToken ct);
    Task<LabourInvoiceDto> CreateAsync(UpsertLabourInvoiceRequest req, CancellationToken ct);
    Task<LabourInvoiceDto> UpdateAsync(Guid id, UpsertLabourInvoiceRequest req, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<LabourInvoiceDto> SubmitAsync(Guid id, CancellationToken ct);
    Task<LabourInvoiceDto> CancelAsync(Guid id, CancellationToken ct);
}

public sealed class LabourInvoiceService(ErpDbContext db, IStockPosting posting, ITenantContext tenant, TimeProvider clock) : ILabourInvoiceService
{
    private const string NumberPrefix = "LI";
    private DateOnly Today => clock.BusinessDate();

    public async Task<PagedResult<LabourInvoiceSummaryDto>> ListAsync(string? status, string? search, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.LabourInvoices.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(i => i.Status == status);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = $"%{search.Trim()}%";
            q = q.Where(i => EF.Functions.ILike(i.Number, like) || EF.Functions.ILike(i.BillingName, like) || EF.Functions.ILike(i.LabourChallan!.Number, like));
        }
        var total = await q.LongCountAsync(ct);
        var items = await q.OrderByDescending(i => i.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(i => new LabourInvoiceSummaryDto(i.Id, i.Number, i.Status, i.InvoiceDate, i.BillingName, i.LabourChallan!.Number, i.GrandTotal, i.CreatedAt))
            .ToListAsync(ct);
        return new PagedResult<LabourInvoiceSummaryDto>(items, page, pageSize, total);
    }

    public async Task<LabourInvoiceDto> GetAsync(Guid id, CancellationToken ct)
    {
        var i = await db.LabourInvoices.AsNoTracking().Include(x => x.Customer).Include(x => x.LabourChallan!).ThenInclude(c => c.LabourWorkOrder)
            .Include(x => x.Lines.OrderBy(l => l.LineNo)).ThenInclude(l => l.Product!).ThenInclude(p => p.Uom)
            .AsSplitQuery().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Labour invoice not found.");
        var company = await db.Organizations.AsNoTracking().Where(o => o.Id == tenant.OrganizationId)
            .Select(o => new CompanyDto(o.Name, o.Address, o.State, o.Phone, o.Email, o.TaxId, o.City, o.PostalCode)).SingleAsync(ct);
        var createdBy = await db.Users.AsNoTracking().Where(u => u.Id == i.CreatedByUserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        var order = i.LabourChallan!.LabourWorkOrder!;
        return new LabourInvoiceDto(i.Id, i.Number, i.Status, i.LabourChallanId, i.LabourChallan.Number, order.Id, order.Number, order.CustomerDcNo,
            i.CustomerId, i.Customer!.Name, i.InvoiceDate, i.DueDate, i.BillingName, i.BillingAddress, i.BillingTaxId, i.BillingState, i.Remarks,
            i.SubTotal, i.TaxTotal, i.RoundOff, i.GrandTotal, SalesInvoiceService.IsInterState(company.State, i.BillingState, i.BillingCountry),
            AmountInWords.Rupees(i.GrandTotal),
            i.Lines.GroupBy(l => l.TaxRate).OrderBy(g => g.Key).Select(g => new TaxSummaryRow(g.Key, g.Sum(l => l.Amount), g.Sum(l => l.TaxAmount))).ToList(),
            company, createdBy, i.CreatedAt, i.SubmittedAt, i.CancelledAt,
            i.Lines.OrderBy(l => l.LineNo).Select(l => new LabourInvoiceLineDto(l.LineNo, l.LabourChallanLineId, l.ProductId, l.Product!.Sku,
                l.Product.Name, l.Product.Uom?.Code, l.Process, l.SacCode, l.Quantity, l.Rate, l.TaxRate, l.Amount, l.TaxAmount, l.Total)).ToList());
    }

    public async Task<LabourInvoiceDto> CreateAsync(UpsertLabourInvoiceRequest req, CancellationToken ct)
    {
        var (challan, customer, sources) = await ValidateAsync(req, ct);
        var date = req.InvoiceDate ?? Today;
        var id = await db.InTransactionAsync(async () =>
        {
            var i = new LabourInvoice
            {
                Id = Guid.NewGuid(), Number = await posting.NextFyNumberAsync(NumberPrefix, date, ct), CreatedByUserId = tenant.UserId,
                Status = DocStatus.Draft,
            };
            Apply(i, req, challan, customer, sources);
            db.LabourInvoices.Add(i);
            await db.SaveChangesAsync(ct);
            return i.Id;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<LabourInvoiceDto> UpdateAsync(Guid id, UpsertLabourInvoiceRequest req, CancellationToken ct)
    {
        var (challan, customer, sources) = await ValidateAsync(req, ct);
        await db.InTransactionAsync(async () =>
        {
            var i = await db.LockAsync<LabourInvoice>("labour_invoices", id, "Labour invoice not found.", ct);
            if (i.Status != DocStatus.Draft) throw new DomainException($"A {i.Status.ToLowerInvariant()} labour invoice can't be edited.");
            if (i.LabourChallanId != req.LabourChallanId) throw new DomainException("An invoice stays with its challan; delete the draft instead.");
            if (FinancialYear.StartYear(req.InvoiceDate ?? Today) != FinancialYear.StartYear(i.InvoiceDate))
                throw new DomainException($"The date must stay in financial year {FinancialYear.Label(i.InvoiceDate)} (the number's year).");
            await db.LabourInvoiceLines.Where(l => l.LabourInvoiceId == id).ExecuteDeleteAsync(ct);
            Apply(i, req, challan, customer, sources);
            foreach (var line in i.Lines) { line.LabourInvoiceId = id; db.LabourInvoiceLines.Add(line); }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct) =>
        await db.InTransactionAsync(async () =>
        {
            var i = await db.LockAsync<LabourInvoice>("labour_invoices", id, "Labour invoice not found.", ct);
            if (i.Status != DocStatus.Draft) throw new DomainException("Only drafts can be deleted; cancel an issued labour invoice instead.");
            db.LabourInvoices.Remove(i);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    public async Task<LabourInvoiceDto> SubmitAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var i = await db.LockAsync<LabourInvoice>("labour_invoices", id, "Labour invoice not found.", ct);
            if (i.Status != DocStatus.Draft) throw new DomainException($"This labour invoice is already {i.Status.ToLowerInvariant()}.");
            var c = await db.LockAsync<LabourChallan>("labour_challans", i.LabourChallanId, "Labour delivery challan not found.", ct);
            if (c.Status != DocStatus.Submitted) throw new DomainException($"Labour delivery challan {c.Number} is {c.Status.ToLowerInvariant()}.");
            var lines = await db.LabourInvoiceLines.AsNoTracking().Where(l => l.LabourInvoiceId == id).ToListAsync(ct);
            var challanLines = await db.LabourChallanLines.Include(l => l.Product).Where(l => l.LabourChallanId == c.Id).ToDictionaryAsync(l => l.Id, ct);
            foreach (var l in lines)
            {
                var cl = challanLines[l.LabourChallanLineId];
                var left = cl.Quantity - cl.InvoicedQty;
                if (l.Quantity > left)
                    throw new DomainException($"Only {left} of {cl.Product!.Sku} on challan {c.Number} are left to bill ({cl.InvoicedQty} of {cl.Quantity} billed).");
                cl.InvoicedQty += l.Quantity;
            }
            var customer = await db.Customers.AsNoTracking().SingleAsync(x => x.Id == i.CustomerId, ct);
            Snapshot(i, customer);
            i.Status = DocStatus.Submitted;
            i.SubmittedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<LabourInvoiceDto> CancelAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var i = await db.LockAsync<LabourInvoice>("labour_invoices", id, "Labour invoice not found.", ct);
            if (i.Status != DocStatus.Submitted) throw new DomainException("Only issued labour invoices can be cancelled.");
            await db.EnsureNotSettledAsync(SettlementKind.LabourInvoice, id, ct);
            await db.LockAsync<LabourChallan>("labour_challans", i.LabourChallanId, "Labour delivery challan not found.", ct);
            var lines = await db.LabourInvoiceLines.AsNoTracking().Where(l => l.LabourInvoiceId == id).ToListAsync(ct);
            var challanLines = await db.LabourChallanLines.Where(l => l.LabourChallanId == i.LabourChallanId).ToDictionaryAsync(l => l.Id, ct);
            foreach (var l in lines)
            {
                var cl = challanLines[l.LabourChallanLineId];
                cl.InvoicedQty = Math.Max(0, cl.InvoicedQty - l.Quantity);
            }
            i.Status = DocStatus.Cancelled;
            i.CancelledAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    private sealed record Source(LabourChallanLine Line, LabourWorkOrderLine OrderLine);

    private void Apply(LabourInvoice i, UpsertLabourInvoiceRequest req, LabourChallan challan, Customer customer, Dictionary<Guid, Source> sources)
    {
        i.LabourChallanId = challan.Id;
        i.CustomerId = challan.CustomerId;
        i.InvoiceDate = req.InvoiceDate ?? Today;
        i.DueDate = req.DueDate ?? i.InvoiceDate.AddDays(customer.PaymentTermsDays);
        i.Remarks = string.IsNullOrWhiteSpace(req.Remarks) ? null : req.Remarks.Trim();
        Snapshot(i, customer);
        i.Lines = req.Lines.Select((l, n) =>
        {
            var s = sources[l.LabourChallanLineId];
            var rate = Money.R2(l.Rate);
            var (_, _, amount, tax) = Money.Line(l.Quantity, rate, 0, l.TaxRate);
            return new LabourInvoiceLine
            {
                LineNo = n + 1, LabourChallanLineId = s.Line.Id, ProductId = s.Line.ProductId, Process = s.OrderLine.Process, SacCode = s.OrderLine.SacCode,
                Quantity = l.Quantity, Rate = rate, TaxRate = l.TaxRate, Amount = amount, TaxAmount = tax, Total = amount + tax,
            };
        }).ToList();
        i.SubTotal = i.Lines.Sum(l => l.Amount);
        i.TaxTotal = i.Lines.Sum(l => l.TaxAmount);
        (i.GrandTotal, i.RoundOff) = Money.RoundToRupee(i.SubTotal + i.TaxTotal);
    }

    private static void Snapshot(LabourInvoice i, Customer c)
    {
        i.BillingName = c.Name;
        i.BillingAddress = SalesInvoiceService.PostalAddress(c);
        i.BillingTaxId = c.TaxId;
        i.BillingState = c.State;
        i.BillingCountry = c.Country;
    }

    /// <summary>Checks the request against the challan as it is now (submit checks again under the challan lock).</summary>
    private async Task<(LabourChallan, Customer, Dictionary<Guid, Source>)> ValidateAsync(UpsertLabourInvoiceRequest req, CancellationToken ct)
    {
        if (req.Lines.Count == 0) throw new DomainException("Add at least one line.");
        if (req.Lines.GroupBy(l => l.LabourChallanLineId).Any(g => g.Count() > 1)) throw new DomainException("Each line can appear only once.");
        var c = await db.LabourChallans.AsNoTracking().Include(x => x.Lines).ThenInclude(l => l.Product)
            .FirstOrDefaultAsync(x => x.Id == req.LabourChallanId, ct) ?? throw new NotFoundException("Labour delivery challan not found.");
        if (c.Status != DocStatus.Submitted)
            throw new DomainException($"Labour delivery challan {c.Number} is {(c.Status == DocStatus.Draft ? "still a draft" : c.Status.ToLowerInvariant())}.");
        var date = req.InvoiceDate ?? Today;
        if (date > Today) throw new DomainException("The invoice date can't be in the future.");
        if (date < c.ChallanDate) throw new DomainException($"The invoice can't be dated before challan {c.Number}.");
        if (req.DueDate is { } due && due < date) throw new DomainException("The due date can't be before the invoice date.");
        var orderLineIds = c.Lines.Select(l => l.LabourWorkOrderLineId).ToList();
        var orderLines = await db.LabourWorkOrderLines.AsNoTracking().Where(l => orderLineIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
        var sources = new Dictionary<Guid, Source>();
        foreach (var l in req.Lines)
        {
            var cl = c.Lines.FirstOrDefault(x => x.Id == l.LabourChallanLineId) ?? throw new DomainException($"A line isn't on challan {c.Number}.");
            if (l.Quantity > cl.Quantity - cl.InvoicedQty)
                throw new DomainException($"Only {cl.Quantity - cl.InvoicedQty} of {cl.Product!.Sku} on challan {c.Number} are left to bill.");
            sources[cl.Id] = new Source(cl, orderLines[cl.LabourWorkOrderLineId]);
        }
        var customer = await db.Customers.AsNoTracking().SingleAsync(x => x.Id == c.CustomerId, ct);
        return (c, customer, sources);
    }
}
