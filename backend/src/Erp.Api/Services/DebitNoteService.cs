using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface IDebitNoteService
{
    Task<PagedResult<DebitNoteSummaryDto>> ListAsync(string? status, string? kind, Guid? vendorId, string? search, int page, int pageSize,
        CancellationToken ct);
    Task<DebitNoteDto> GetAsync(Guid id, CancellationToken ct);
    Task<DebitNoteDto> CreateAsync(UpsertDebitNoteRequest req, CancellationToken ct);
    Task<DebitNoteDto> UpdateAsync(Guid id, UpsertDebitNoteRequest req, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<DebitNoteDto> SubmitAsync(Guid id, CancellationToken ct);
    Task<DebitNoteDto> CancelAsync(Guid id, CancellationToken ct);
    /// <summary>Lines of the vendor a note of this kind can be raised on (rejected GRN lines or submitted bill lines).</summary>
    Task<IReadOnlyList<DebitableLineDto>> DebitableAsync(Guid vendorId, string kind, CancellationToken ct);
}

/// <summary>
/// Debit Note (ROADMAP.md Phase 1). Rejection: rejected GRN quantity returned to the vendor, at the PO line's rate,
/// discount and GST; submit raises goods_receipt_lines.returned_qty (≤ rejected_qty). Rate Difference: part of a
/// submitted purchase bill debited back, rate = difference per unit, GST of the bill line; submit raises
/// purchase_bill_lines.debited_amount (≤ the line's amount). No stock moves either way. Submit and cancel lock the note,
/// then its GRNs or bills in id order. GRN cancel / re-inspection and bill cancel refuse while a live note uses them.
/// </summary>
public sealed class DebitNoteService(ErpDbContext db, IStockPosting posting, ITenantContext tenant, TimeProvider clock) : IDebitNoteService
{
    private const string NumberPrefix = "DN";
    private DateOnly Today => clock.BusinessDate();

    public async Task<PagedResult<DebitNoteSummaryDto>> ListAsync(string? status, string? kind, Guid? vendorId, string? search, int page,
        int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.DebitNotes.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(d => d.Status == status);
        if (!string.IsNullOrWhiteSpace(kind)) q = q.Where(d => d.Kind == kind);
        if (vendorId is not null) q = q.Where(d => d.VendorId == vendorId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = $"%{search.Trim()}%";
            q = q.Where(d => EF.Functions.ILike(d.Number, like) || EF.Functions.ILike(d.Vendor!.Name, like) || EF.Functions.ILike(d.Reason, like));
        }
        var total = await q.LongCountAsync(ct);
        var items = await q.OrderByDescending(d => d.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(d => new DebitNoteSummaryDto(d.Id, d.Number, d.Kind, d.Status, d.NoteDate, d.Vendor!.Name, d.Reason, d.Lines.Count,
                d.GrandTotal, d.CreatedAt))
            .ToListAsync(ct);
        return new PagedResult<DebitNoteSummaryDto>(items, page, pageSize, total);
    }

    public async Task<DebitNoteDto> GetAsync(Guid id, CancellationToken ct)
    {
        var d = await db.DebitNotes.AsNoTracking().Include(x => x.Vendor)
            .Include(x => x.Lines.OrderBy(l => l.LineNo)).ThenInclude(l => l.Product!).ThenInclude(p => p.Uom)
            .AsSplitQuery().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Debit note not found.");
        var sourceIds = d.Lines.Select(l => l.SourceDocumentId).Distinct().ToList();
        var numbers = d.Kind == DebitNoteKind.Rejection
            ? await db.GoodsReceipts.AsNoTracking().Where(g => sourceIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => g.Number, ct)
            : await db.PurchaseBills.AsNoTracking().Where(b => sourceIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Number, ct);
        var companyState = await db.Organizations.AsNoTracking().Where(o => o.Id == tenant.OrganizationId).Select(o => o.State)
            .FirstOrDefaultAsync(ct);
        var createdBy = await db.Users.AsNoTracking().Where(u => u.Id == d.CreatedByUserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        return new DebitNoteDto(d.Id, d.Number, d.Kind, d.Status, d.VendorId, d.Vendor!.Name, d.VendorState, d.Vendor.TaxId, d.NoteDate,
            d.Reason, d.Remarks, d.SubTotal, d.TaxTotal, d.RoundOff, d.GrandTotal, SalesInvoiceService.IsInterState(companyState, d.VendorState, d.VendorCountry),
            AmountInWords.Rupees(d.GrandTotal), createdBy, d.CreatedAt, d.SubmittedAt, d.CancelledAt,
            d.Lines.OrderBy(l => l.LineNo).Select(l => new DebitNoteLineDto(l.Id, l.LineNo, (l.GoodsReceiptLineId ?? l.PurchaseBillLineId)!.Value,
                l.SourceDocumentId, numbers.GetValueOrDefault(l.SourceDocumentId) ?? "", l.ProductId, l.Product!.Sku, l.Product.Name,
                l.Product.Uom?.Code, l.Quantity, l.Rate, l.DiscountPercent, l.TaxRate, l.Amount, l.TaxAmount)).ToList());
    }

    public async Task<IReadOnlyList<DebitableLineDto>> DebitableAsync(Guid vendorId, string kind, CancellationToken ct)
    {
        if (kind == DebitNoteKind.Rejection)
            return await (from l in db.GoodsReceiptLines.AsNoTracking()
                          join g in db.GoodsReceipts on l.GoodsReceiptId equals g.Id
                          join pl in db.PurchaseOrderLines on l.PurchaseOrderLineId equals pl.Id
                          where g.VendorId == vendorId && g.Status == DocStatus.Submitted && g.InspectionStatus == InspectionStatus.Inspected
                                && l.RejectedQty > l.ReturnedQty
                          orderby g.GrnDate, g.Number, l.LineNo
                          select new DebitableLineDto(l.Id, g.Id, g.Number, g.GrnDate, l.RejectionReason, l.ProductId, l.Product!.Sku,
                              l.Product.Name, l.Product.Uom!.Code, l.RejectedQty - l.ReturnedQty, pl.Rate, pl.DiscountPercent, pl.TaxRate, 0m))
                .Take(500).ToListAsync(ct);
        if (kind == DebitNoteKind.RateDifference)
            return await (from l in db.PurchaseBillLines.AsNoTracking()
                          join b in db.PurchaseBills on l.PurchaseBillId equals b.Id
                          where b.VendorId == vendorId && b.Status == DocStatus.Submitted && l.Amount > l.DebitedAmount
                          orderby b.BillDate, b.Number, l.LineNo
                          select new DebitableLineDto(l.Id, b.Id, b.Number, b.BillDate, b.VendorInvoiceNo, l.ProductId, l.Product!.Sku,
                              l.Product.Name, l.Product.Uom!.Code, l.Quantity, l.Rate, l.DiscountPercent, l.TaxRate, l.Amount - l.DebitedAmount))
                .Take(500).ToListAsync(ct);
        throw new DomainException("Kind must be Rejection or Rate Difference.");
    }

    public async Task<DebitNoteDto> CreateAsync(UpsertDebitNoteRequest req, CancellationToken ct)
    {
        var sources = await ValidateAsync(req, ct);
        var date = req.NoteDate ?? Today;
        var id = await db.InTransactionAsync(async () =>
        {
            var d = new DebitNote
            {
                Id = Guid.NewGuid(), Number = await posting.NextFyNumberAsync(NumberPrefix, date, ct),
                CreatedByUserId = tenant.UserId, Status = DocStatus.Draft,
            };
            Apply(d, req, sources);
            await SnapshotVendorAsync(d, ct);
            db.DebitNotes.Add(d);
            await db.SaveChangesAsync(ct);
            return d.Id;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<DebitNoteDto> UpdateAsync(Guid id, UpsertDebitNoteRequest req, CancellationToken ct)
    {
        var sources = await ValidateAsync(req, ct);
        await db.InTransactionAsync(async () =>
        {
            var d = await db.LockAsync<DebitNote>("debit_notes", id, "Debit note not found.", ct);
            if (d.Status != DocStatus.Draft) throw new DomainException($"A {d.Status.ToLowerInvariant()} debit note can't be edited.");
            if (d.Kind != req.Kind) throw new DomainException("The kind of a debit note can't change; delete the draft and raise a new one.");
            if (FinancialYear.StartYear(req.NoteDate ?? Today) != FinancialYear.StartYear(d.NoteDate))
                throw new DomainException($"The date must stay in financial year {FinancialYear.Label(d.NoteDate)} (the number's year).");
            await db.DebitNoteLines.Where(l => l.DebitNoteId == id).ExecuteDeleteAsync(ct);
            Apply(d, req, sources);
            await SnapshotVendorAsync(d, ct);
            foreach (var line in d.Lines) { line.DebitNoteId = id; db.DebitNoteLines.Add(line); }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct) =>
        await db.InTransactionAsync(async () =>
        {
            var d = await db.LockAsync<DebitNote>("debit_notes", id, "Debit note not found.", ct);
            if (d.Status != DocStatus.Draft) throw new DomainException("Only drafts can be deleted; cancel a submitted debit note instead.");
            db.DebitNotes.Remove(d);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    public async Task<DebitNoteDto> SubmitAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var d = await db.LockAsync<DebitNote>("debit_notes", id, "Debit note not found.", ct);
            if (d.Status != DocStatus.Draft) throw new DomainException($"This debit note is already {d.Status.ToLowerInvariant()}.");
            await SnapshotVendorAsync(d, ct);
            var lines = await db.DebitNoteLines.Where(l => l.DebitNoteId == id).OrderBy(l => l.LineNo).ToListAsync(ct);
            if (d.Kind == DebitNoteKind.Rejection)
            {
                var grnLines = await LockGrnsAsync(lines, checkState: true, ct);
                foreach (var l in lines)
                {
                    var gl = grnLines[l.GoodsReceiptLineId!.Value];
                    var left = gl.RejectedQty - gl.ReturnedQty;
                    if (l.Quantity > left)
                        throw new DomainException($"Only {Math.Max(0, left)} more of {gl.Product!.Sku} can be returned " +
                                                  $"({gl.ReturnedQty} of {gl.RejectedQty} rejected already returned).");
                    gl.ReturnedQty += l.Quantity;
                }
            }
            else
            {
                var billLines = await LockBillsAsync(lines, checkState: true, ct);
                foreach (var l in lines)
                {
                    var bl = billLines[l.PurchaseBillLineId!.Value];
                    var left = bl.Amount - bl.DebitedAmount;
                    if (l.Amount > left)
                        throw new DomainException($"Only {left:0.00} more of {bl.Product!.Sku}'s billed amount can be debited " +
                                                  $"({bl.DebitedAmount:0.00} of {bl.Amount:0.00} already debited).");
                    bl.DebitedAmount += l.Amount;
                }
                // Under the bill locks, which payments take too: the note can't debit money that was already paid.
                await db.EnsureNoteFitsAsync(SettlementKind.PurchaseBill,
                    lines.Select(l => (l.SourceDocumentId, l.Amount + l.TaxAmount + (l.LineNo == 1 ? d.RoundOff : 0m))), ct);
            }
            d.Status = DocStatus.Submitted;
            d.SubmittedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<DebitNoteDto> CancelAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var d = await db.LockAsync<DebitNote>("debit_notes", id, "Debit note not found.", ct);
            if (d.Status != DocStatus.Submitted) throw new DomainException("Only submitted debit notes can be cancelled.");
            var lines = await db.DebitNoteLines.AsNoTracking().Where(l => l.DebitNoteId == id).ToListAsync(ct);
            if (d.Kind == DebitNoteKind.Rejection)
            {
                var grnLines = await LockGrnsAsync(lines, checkState: false, ct);
                foreach (var l in lines) { var gl = grnLines[l.GoodsReceiptLineId!.Value]; gl.ReturnedQty = Math.Max(0, gl.ReturnedQty - l.Quantity); }
            }
            else
            {
                var billLines = await LockBillsAsync(lines, checkState: false, ct);
                foreach (var l in lines) { var bl = billLines[l.PurchaseBillLineId!.Value]; bl.DebitedAmount = Math.Max(0, bl.DebitedAmount - l.Amount); }
            }
            d.Status = DocStatus.Cancelled;
            d.CancelledAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    /// <summary>Locks the note's GRNs in id order and loads their lines, tracked.</summary>
    private async Task<Dictionary<Guid, GoodsReceiptLine>> LockGrnsAsync(IEnumerable<DebitNoteLine> lines, bool checkState, CancellationToken ct)
    {
        var ids = lines.Select(l => l.SourceDocumentId).Distinct().OrderBy(x => x).ToList();
        foreach (var gid in ids)
        {
            var g = await db.LockAsync<GoodsReceipt>("goods_receipts", gid, "Goods received note not found.", ct);
            if (checkState) EnsureReturnable(g);
        }
        return await db.GoodsReceiptLines.Include(l => l.Product).Where(l => ids.Contains(l.GoodsReceiptId)).ToDictionaryAsync(l => l.Id, ct);
    }

    /// <summary>Locks the note's purchase bills in id order and loads their lines, tracked.</summary>
    private async Task<Dictionary<Guid, PurchaseBillLine>> LockBillsAsync(IEnumerable<DebitNoteLine> lines, bool checkState, CancellationToken ct)
    {
        var ids = lines.Select(l => l.SourceDocumentId).Distinct().OrderBy(x => x).ToList();
        foreach (var bid in ids)
        {
            var b = await db.LockAsync<PurchaseBill>("purchase_bills", bid, "Purchase bill not found.", ct);
            if (checkState && b.Status != DocStatus.Submitted) throw new DomainException($"Purchase bill {b.Number} is {b.Status.ToLowerInvariant()}.");
        }
        return await db.PurchaseBillLines.Include(l => l.Product).Where(l => ids.Contains(l.PurchaseBillId)).ToDictionaryAsync(l => l.Id, ct);
    }

    private static void EnsureReturnable(GoodsReceipt g)
    {
        if (g.Status != DocStatus.Submitted) throw new DomainException($"GRN {g.Number} is {g.Status.ToLowerInvariant()}.");
        if (g.InspectionStatus != InspectionStatus.Inspected) throw new DomainException($"GRN {g.Number} hasn't been inspected yet.");
    }

    /// <summary>What each request line is raised on: source document, product, discount and GST (the rate comes from the request).</summary>
    private sealed record Source(Guid LineId, Guid DocumentId, Guid ProductId, decimal DiscountPercent, decimal TaxRate);

    /// <summary>Copies the vendor's state and country onto the document (on save and again on submit): they decide CGST + SGST or IGST.</summary>
    private async Task SnapshotVendorAsync(DebitNote x, CancellationToken ct)
    {
        var v = await db.Vendors.AsNoTracking().Where(v => v.Id == x.VendorId).Select(v => new { v.State, v.Country }).SingleAsync(ct);
        (x.VendorState, x.VendorCountry) = (v.State, v.Country);
    }

    private void Apply(DebitNote d, UpsertDebitNoteRequest req, Dictionary<Guid, Source> sources)
    {
        d.Kind = req.Kind;
        d.VendorId = req.VendorId;
        d.NoteDate = req.NoteDate ?? Today;
        d.Reason = req.Reason.Trim();
        d.Remarks = string.IsNullOrWhiteSpace(req.Remarks) ? null : req.Remarks.Trim();
        d.Lines = req.Lines.Select((l, i) =>
        {
            var s = sources[l.SourceLineId];
            var (_, _, amount, tax) = Money.Line(l.Quantity, l.Rate, s.DiscountPercent, s.TaxRate);
            return new DebitNoteLine
            {
                LineNo = i + 1, GoodsReceiptLineId = req.Kind == DebitNoteKind.Rejection ? s.LineId : null,
                PurchaseBillLineId = req.Kind == DebitNoteKind.RateDifference ? s.LineId : null, SourceDocumentId = s.DocumentId,
                ProductId = s.ProductId, Quantity = l.Quantity, Rate = l.Rate, DiscountPercent = s.DiscountPercent, TaxRate = s.TaxRate,
                Amount = amount, TaxAmount = tax,
            };
        }).ToList();
        var t = PurchaseOrderService.Totals(d.Lines.Select(l => (l.Amount, l.TaxAmount, l.TaxRate)).ToList(), 0, 0, 0, 0);
        d.SubTotal = t.SubTotal;
        d.TaxTotal = t.TaxTotal;
        (d.GrandTotal, d.RoundOff) = (t.GrandTotal, t.RoundOff);
    }

    /// <summary>Checks the request against the GRNs / bills as they are now (submit checks again under the locks).</summary>
    private async Task<Dictionary<Guid, Source>> ValidateAsync(UpsertDebitNoteRequest req, CancellationToken ct)
    {
        if (!DebitNoteKind.All.Contains(req.Kind)) throw new DomainException("Kind must be Rejection or Rate Difference.");
        if (req.Lines.Count == 0) throw new DomainException("Add at least one line.");
        if (req.Lines.GroupBy(l => l.SourceLineId).Any(g => g.Count() > 1)) throw new DomainException("Each line can appear only once.");
        if (string.IsNullOrWhiteSpace(req.Reason)) throw new DomainException("Give the reason for the debit note.");
        if (!await db.Vendors.AnyAsync(v => v.Id == req.VendorId, ct)) throw new NotFoundException("Vendor not found.");
        var date = req.NoteDate ?? Today;
        if (date > Today) throw new DomainException("The date can't be in the future.");
        var ids = req.Lines.Select(l => l.SourceLineId).ToList();
        var sources = new Dictionary<Guid, Source>();

        if (req.Kind == DebitNoteKind.Rejection)
        {
            var lines = await db.GoodsReceiptLines.AsNoTracking().Include(l => l.Product).Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
            if (lines.Count != ids.Count) throw new DomainException("A line isn't a GRN line of this vendor.");
            var grnIds = lines.Values.Select(l => l.GoodsReceiptId).Distinct().ToList();
            var grns = await db.GoodsReceipts.AsNoTracking().Where(g => grnIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, ct);
            var poLineIds = lines.Values.Select(l => l.PurchaseOrderLineId).ToList();
            var poLines = await db.PurchaseOrderLines.AsNoTracking().Where(l => poLineIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
            foreach (var g in grns.Values)
            {
                if (g.VendorId != req.VendorId) throw new DomainException($"GRN {g.Number} is from another vendor.");
                EnsureReturnable(g);
                if (date < g.GrnDate) throw new DomainException($"The date can't be before GRN {g.Number}'s date.");
            }
            foreach (var l in req.Lines)
            {
                var gl = lines[l.SourceLineId];
                if (l.Quantity > gl.RejectedQty - gl.ReturnedQty)
                    throw new DomainException($"Only {Math.Max(0, gl.RejectedQty - gl.ReturnedQty)} of {gl.Product!.Sku} on GRN " +
                                              $"{grns[gl.GoodsReceiptId].Number} are rejected and not yet returned.");
                var pl = poLines[gl.PurchaseOrderLineId];
                sources[gl.Id] = new Source(gl.Id, gl.GoodsReceiptId, gl.ProductId, pl.DiscountPercent, pl.TaxRate);
            }
        }
        else
        {
            var lines = await db.PurchaseBillLines.AsNoTracking().Include(l => l.Product).Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
            if (lines.Count != ids.Count) throw new DomainException("A line isn't a purchase bill line of this vendor.");
            var billIds = lines.Values.Select(l => l.PurchaseBillId).Distinct().ToList();
            var bills = await db.PurchaseBills.AsNoTracking().Where(b => billIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, ct);
            foreach (var b in bills.Values)
            {
                if (b.VendorId != req.VendorId) throw new DomainException($"Purchase bill {b.Number} is from another vendor.");
                if (b.Status != DocStatus.Submitted) throw new DomainException($"Purchase bill {b.Number} is {b.Status.ToLowerInvariant()}.");
                if (date < b.BillDate) throw new DomainException($"The date can't be before bill {b.Number}'s date.");
            }
            foreach (var l in req.Lines)
            {
                var bl = lines[l.SourceLineId];
                if (l.Quantity > bl.Quantity) throw new DomainException($"{bl.Product!.Sku}: only {bl.Quantity} were billed.");
                if (l.Rate > bl.Rate) throw new DomainException($"{bl.Product!.Sku}: the difference can't be more than the billed rate {bl.Rate:0.00}.");
                var (_, _, amount, _) = Money.Line(l.Quantity, l.Rate, 0, bl.TaxRate);
                if (amount > bl.Amount - bl.DebitedAmount)
                    throw new DomainException($"{bl.Product!.Sku}: only {bl.Amount - bl.DebitedAmount:0.00} of the billed amount is left to debit.");
                sources[bl.Id] = new Source(bl.Id, bl.PurchaseBillId, bl.ProductId, 0, bl.TaxRate);
            }
        }
        return sources;
    }
}
