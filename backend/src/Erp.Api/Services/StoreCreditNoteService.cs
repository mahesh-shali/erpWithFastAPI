using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface IStoreCreditNoteService
{
    Task<PagedResult<StoreCreditNoteSummaryDto>> ListAsync(string? status, Guid? goodsReceiptId, string? search, int page, int pageSize,
        CancellationToken ct);
    Task<StoreCreditNoteDto> GetAsync(Guid id, CancellationToken ct);
    Task<StoreCreditNoteDto> CreateAsync(UpsertStoreCreditNoteRequest req, CancellationToken ct);
    Task<StoreCreditNoteDto> UpdateAsync(Guid id, UpsertStoreCreditNoteRequest req, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<StoreCreditNoteDto> SubmitAsync(Guid id, CancellationToken ct);
    Task<StoreCreditNoteDto> CancelAsync(Guid id, CancellationToken ct);
    /// <summary>Inspected GRNs with accepted quantity not yet taken into stores.</summary>
    Task<IReadOnlyList<CreditableReceiptDto>> OpenReceiptsAsync(CancellationToken ct);
    /// <summary>The GRN's lines with what can still be credited and the rate it goes in at.</summary>
    Task<IReadOnlyList<CreditableLineDto>> CreditableLinesAsync(Guid goodsReceiptId, CancellationToken ct);
}

/// <summary>
/// Store Credit Note (ROADMAP.md Phase 1): the accepted quantities of an inspected GRN go into a store.
/// Draft → Submitted (stock in through <see cref="IStockPosting"/> at the PO line's rate after discount; the GRN lines'
/// credited_qty goes up) → Cancelled (the voucher's ledger rows are reversed, credited_qty goes back down).
/// Submit and cancel lock the SCN, then the GRN (the GRN's own cancel and inspection lock the GRN and refuse while an
/// SCN is live).
/// </summary>
public sealed class StoreCreditNoteService(ErpDbContext db, IStockPosting posting, ITenantContext tenant, TimeProvider clock)
    : IStoreCreditNoteService
{
    private const string NumberPrefix = "SCN";
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<PagedResult<StoreCreditNoteSummaryDto>> ListAsync(string? status, Guid? goodsReceiptId, string? search,
        int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.StoreCreditNotes.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(s => s.Status == status);
        if (goodsReceiptId is not null) q = q.Where(s => s.GoodsReceiptId == goodsReceiptId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = $"%{search.Trim()}%";
            q = q.Where(s => EF.Functions.ILike(s.Number, like) || EF.Functions.ILike(s.GoodsReceipt!.Number, like)
                             || EF.Functions.ILike(s.Vendor!.Name, like) || EF.Functions.ILike(s.Store!.Name, like));
        }
        var total = await q.LongCountAsync(ct);
        var items = await q.OrderByDescending(s => s.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(s => new StoreCreditNoteSummaryDto(s.Id, s.Number, s.Status, s.ScnDate, s.GoodsReceipt!.Number, s.Vendor!.Name,
                s.Store!.Name, s.Lines.Sum(l => l.Quantity), s.TotalValue, s.CreatedAt))
            .ToListAsync(ct);
        return new PagedResult<StoreCreditNoteSummaryDto>(items, page, pageSize, total);
    }

    public async Task<StoreCreditNoteDto> GetAsync(Guid id, CancellationToken ct)
    {
        var s = await db.StoreCreditNotes.AsNoTracking().Include(x => x.GoodsReceipt!).ThenInclude(g => g.PurchaseOrder)
            .Include(x => x.Vendor).Include(x => x.Store)
            .Include(x => x.Lines.OrderBy(l => l.LineNo)).ThenInclude(l => l.Product!).ThenInclude(p => p.Uom)
            .AsSplitQuery().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Store credit note not found.");
        var lineIds = s.Lines.Select(l => l.GoodsReceiptLineId).ToList();
        var grnLines = await db.GoodsReceiptLines.AsNoTracking().Where(l => lineIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
        var createdBy = await db.Users.AsNoTracking().Where(u => u.Id == s.CreatedByUserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        return new StoreCreditNoteDto(s.Id, s.Number, s.Status, s.GoodsReceiptId, s.GoodsReceipt!.Number, s.GoodsReceipt.PurchaseOrder!.Number,
            s.VendorId, s.Vendor!.Name, s.StoreId, s.Store!.Name, s.ScnDate, s.Remarks, s.Lines.Sum(l => l.Quantity),
            s.Status == DocStatus.Draft ? s.Lines.Sum(l => l.Amount) : s.TotalValue, createdBy, s.CreatedAt, s.SubmittedAt, s.CancelledAt,
            s.Lines.OrderBy(l => l.LineNo).Select(l =>
            {
                var gl = grnLines.GetValueOrDefault(l.GoodsReceiptLineId);
                return new StoreCreditNoteLineDto(l.Id, l.LineNo, l.GoodsReceiptLineId, l.ProductId, l.Product!.Sku, l.Product.Name,
                    l.Product.Uom?.Code, gl?.AcceptedQty ?? 0, gl?.CreditedQty ?? 0, Math.Max(0, (gl?.AcceptedQty ?? 0) - (gl?.CreditedQty ?? 0)),
                    l.Quantity, l.Rate, l.Amount);
            }).ToList());
    }

    public async Task<IReadOnlyList<CreditableReceiptDto>> OpenReceiptsAsync(CancellationToken ct) =>
        await db.GoodsReceipts.AsNoTracking()
            .Where(g => g.Status == DocStatus.Submitted && g.InspectionStatus == InspectionStatus.Inspected
                        && g.Lines.Any(l => l.AcceptedQty > l.CreditedQty))
            .OrderByDescending(g => g.GrnDate).ThenByDescending(g => g.Number).Take(500)
            .Select(g => new CreditableReceiptDto(g.Id, g.Number, g.GrnDate, g.PurchaseOrder!.Number, g.Vendor!.Name,
                g.Lines.Sum(l => l.AcceptedQty - l.CreditedQty)))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<CreditableLineDto>> CreditableLinesAsync(Guid goodsReceiptId, CancellationToken ct)
    {
        var lines = await db.GoodsReceiptLines.AsNoTracking().Include(l => l.Product!).ThenInclude(p => p.Uom)
            .Where(l => l.GoodsReceiptId == goodsReceiptId).OrderBy(l => l.LineNo).ToListAsync(ct);
        if (lines.Count == 0 && !await db.GoodsReceipts.AnyAsync(g => g.Id == goodsReceiptId, ct))
            throw new NotFoundException("Goods received note not found.");
        var rates = await RatesAsync(lines, ct);
        return lines.Select(l => new CreditableLineDto(l.Id, l.LineNo, l.ProductId, l.Product!.Sku, l.Product.Name, l.Product.Uom?.Code,
            l.AcceptedQty, l.CreditedQty, Math.Max(0, l.AcceptedQty - l.CreditedQty), rates[l.Id])).ToList();
    }

    public async Task<StoreCreditNoteDto> CreateAsync(UpsertStoreCreditNoteRequest req, CancellationToken ct)
    {
        var (grn, lines, rates) = await ValidateAsync(req, ct);
        var date = req.ScnDate ?? Today;
        var id = await db.InTransactionAsync(async () =>
        {
            var s = new StoreCreditNote
            {
                Id = Guid.NewGuid(), Number = await posting.NextFyNumberAsync(NumberPrefix, date, ct),
                CreatedByUserId = tenant.UserId, Status = DocStatus.Draft,
            };
            Apply(s, req, grn, lines, rates);
            db.StoreCreditNotes.Add(s);
            await db.SaveChangesAsync(ct);
            return s.Id;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<StoreCreditNoteDto> UpdateAsync(Guid id, UpsertStoreCreditNoteRequest req, CancellationToken ct)
    {
        var (grn, lines, rates) = await ValidateAsync(req, ct);
        await db.InTransactionAsync(async () =>
        {
            var s = await db.LockAsync<StoreCreditNote>("store_credit_notes", id, "Store credit note not found.", ct);
            if (s.Status != DocStatus.Draft) throw new DomainException($"A {s.Status.ToLowerInvariant()} store credit note can't be edited.");
            if (FinancialYear.StartYear(req.ScnDate ?? Today) != FinancialYear.StartYear(s.ScnDate))
                throw new DomainException($"The date must stay in financial year {FinancialYear.Label(s.ScnDate)} (the number's year).");
            await db.StoreCreditNoteLines.Where(l => l.StoreCreditNoteId == id).ExecuteDeleteAsync(ct);
            Apply(s, req, grn, lines, rates);
            foreach (var line in s.Lines) { line.StoreCreditNoteId = id; db.StoreCreditNoteLines.Add(line); }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct) =>
        await db.InTransactionAsync(async () =>
        {
            var s = await db.LockAsync<StoreCreditNote>("store_credit_notes", id, "Store credit note not found.", ct);
            if (s.Status != DocStatus.Draft) throw new DomainException("Only drafts can be deleted; cancel a submitted store credit note instead.");
            db.StoreCreditNotes.Remove(s);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    public async Task<StoreCreditNoteDto> SubmitAsync(Guid id, CancellationToken ct)
    {
        await posting.EnsureDefaultStoreAsync(ct);
        await db.InTransactionAsync(async () =>
        {
            var s = await db.LockAsync<StoreCreditNote>("store_credit_notes", id, "Store credit note not found.", ct);
            if (s.Status != DocStatus.Draft) throw new DomainException($"This store credit note is already {s.Status.ToLowerInvariant()}.");
            var grn = await db.LockAsync<GoodsReceipt>("goods_receipts", s.GoodsReceiptId, "Goods received note not found.", ct);
            EnsureCreditable(grn);
            await EnsureStoreActiveAsync(s.StoreId, ct);
            var lines = await db.StoreCreditNoteLines.Where(l => l.StoreCreditNoteId == id).OrderBy(l => l.LineNo).ToListAsync(ct);
            var grnLines = await db.GoodsReceiptLines.Include(l => l.Product)
                .Where(l => l.GoodsReceiptId == grn.Id).ToDictionaryAsync(l => l.Id, ct);
            // Rates again now: material sent on a subcontract challan since the draft was saved counts too.
            var rates = await RatesAsync(grnLines.Values, ct);
            foreach (var l in lines)
            {
                var gl = grnLines.GetValueOrDefault(l.GoodsReceiptLineId) ?? throw new DomainException("A line no longer belongs to the GRN.");
                l.Rate = rates[gl.Id];
                l.Amount = Money.R2(l.Quantity * l.Rate);
                var left = gl.AcceptedQty - gl.CreditedQty;
                if (l.Quantity > left)
                    throw new DomainException($"Only {Math.Max(0, left)} more of {gl.Product!.Sku} can go into stores " +
                                              $"({gl.CreditedQty} of {gl.AcceptedQty} accepted already in).");
                gl.CreditedQty += l.Quantity;
            }
            var posted = await posting.PostAsync(
                lines.Select(l => new StockMovement(l.ProductId, s.StoreId, l.Quantity, l.Rate)).ToList(),
                new Voucher(VoucherType.StoreCreditNote, s.Id, s.Number, s.ScnDate), ct);
            s.TotalValue = posted.Sum(p => p.ValueChange);
            s.Status = DocStatus.Submitted;
            s.SubmittedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<StoreCreditNoteDto> CancelAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var s = await db.LockAsync<StoreCreditNote>("store_credit_notes", id, "Store credit note not found.", ct);
            if (s.Status != DocStatus.Submitted) throw new DomainException("Only submitted store credit notes can be cancelled.");
            await db.LockAsync<GoodsReceipt>("goods_receipts", s.GoodsReceiptId, "Goods received note not found.", ct);
            // The items go back out at the rates they came in at; fails (insufficient stock) if they were already used.
            var rows = await db.StockLedger.AsNoTracking()
                .Where(l => l.VoucherId == s.Id && l.VoucherType == VoucherType.StoreCreditNote && !l.IsReversal)
                .OrderByDescending(l => l.Id).ToListAsync(ct);
            await posting.PostAsync(rows.Select(r => new StockMovement(r.ProductId, r.StoreId, -r.QtyChange, r.Rate)).ToList(),
                new Voucher(VoucherType.StoreCreditNote, s.Id, s.Number, Today, IsReversal: true), ct);
            var lines = await db.StoreCreditNoteLines.AsNoTracking().Where(l => l.StoreCreditNoteId == id).ToListAsync(ct);
            var ids = lines.Select(l => l.GoodsReceiptLineId).ToList();
            var grnLines = await db.GoodsReceiptLines.Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
            foreach (var l in lines)
                if (grnLines.TryGetValue(l.GoodsReceiptLineId, out var gl)) gl.CreditedQty = Math.Max(0, gl.CreditedQty - l.Quantity);
            s.Status = DocStatus.Cancelled;
            s.CancelledAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    private static void EnsureCreditable(GoodsReceipt g)
    {
        if (g.Status != DocStatus.Submitted) throw new DomainException($"GRN {g.Number} is {g.Status.ToLowerInvariant()}.");
        if (g.InspectionStatus != InspectionStatus.Inspected) throw new DomainException($"GRN {g.Number} hasn't been inspected yet.");
    }

    private async Task EnsureStoreActiveAsync(Guid storeId, CancellationToken ct)
    {
        var store = await db.Stores.AsNoTracking().FirstOrDefaultAsync(x => x.Id == storeId, ct) ?? throw new NotFoundException("Store not found.");
        if (!store.IsActive) throw new DomainException($"Store {store.Name} is inactive.");
    }

    /// <summary>
    /// Rate of each GRN line: its PO line's amount after discount / quantity (before tax), plus, on a subcontract order,
    /// the value of material sent for that PO line / ordered quantity (<see cref="SubcontractMaterial"/>).
    /// </summary>
    private async Task<Dictionary<Guid, decimal>> RatesAsync(IReadOnlyCollection<GoodsReceiptLine> lines, CancellationToken ct)
    {
        var poLineIds = lines.Select(l => l.PurchaseOrderLineId).Distinct().ToList();
        var poLines = await db.PurchaseOrderLines.AsNoTracking().Where(l => poLineIds.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, l => l.Quantity == 0 ? 0m : Math.Round(l.Amount / l.Quantity, 4, MidpointRounding.AwayFromZero), ct);
        var material = await SubcontractMaterial.RatesAsync(db, poLineIds, ct);
        return lines.ToDictionary(l => l.Id, l => poLines.GetValueOrDefault(l.PurchaseOrderLineId) + material.GetValueOrDefault(l.PurchaseOrderLineId));
    }

    private void Apply(StoreCreditNote s, UpsertStoreCreditNoteRequest req, GoodsReceipt grn,
        Dictionary<Guid, GoodsReceiptLine> lines, Dictionary<Guid, decimal> rates)
    {
        s.GoodsReceiptId = grn.Id;
        s.VendorId = grn.VendorId;
        s.StoreId = req.StoreId;
        s.ScnDate = req.ScnDate ?? Today;
        s.Remarks = string.IsNullOrWhiteSpace(req.Remarks) ? null : req.Remarks.Trim();
        s.Lines = req.Lines.Select((l, i) =>
        {
            var rate = rates[l.GoodsReceiptLineId];
            return new StoreCreditNoteLine
            {
                LineNo = i + 1, GoodsReceiptLineId = l.GoodsReceiptLineId, ProductId = lines[l.GoodsReceiptLineId].ProductId,
                Quantity = l.Quantity, Rate = rate, Amount = Money.R2(l.Quantity * rate),
            };
        }).ToList();
        s.TotalValue = s.Lines.Sum(l => l.Amount);
    }

    /// <summary>Checks the request against the GRN as it is now (submit checks the quantities again under the lock).</summary>
    private async Task<(GoodsReceipt Grn, Dictionary<Guid, GoodsReceiptLine> Lines, Dictionary<Guid, decimal> Rates)> ValidateAsync(
        UpsertStoreCreditNoteRequest req, CancellationToken ct)
    {
        if (req.Lines.Count == 0) throw new DomainException("Take at least one item into stores.");
        if (req.Lines.GroupBy(l => l.GoodsReceiptLineId).Any(g => g.Count() > 1)) throw new DomainException("Each GRN line can appear only once.");
        var grn = await db.GoodsReceipts.AsNoTracking().Include(g => g.Lines).ThenInclude(l => l.Product)
            .FirstOrDefaultAsync(g => g.Id == req.GoodsReceiptId, ct) ?? throw new NotFoundException("Goods received note not found.");
        EnsureCreditable(grn);
        await EnsureStoreActiveAsync(req.StoreId, ct);
        var date = req.ScnDate ?? Today;
        if (date > Today) throw new DomainException("The date can't be in the future.");
        if (date < grn.GrnDate) throw new DomainException("The date can't be before the GRN date.");
        var byId = grn.Lines.ToDictionary(l => l.Id);
        foreach (var l in req.Lines)
        {
            var gl = byId.GetValueOrDefault(l.GoodsReceiptLineId) ?? throw new DomainException("A line doesn't belong to this GRN.");
            if (l.Quantity > gl.AcceptedQty - gl.CreditedQty)
                throw new DomainException($"Only {Math.Max(0, gl.AcceptedQty - gl.CreditedQty)} of {gl.Product!.Sku} are accepted and not yet in stores.");
        }
        return (grn, byId, await RatesAsync(grn.Lines, ct));
    }
}
