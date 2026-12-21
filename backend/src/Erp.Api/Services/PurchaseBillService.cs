using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface IPurchaseBillService
{
    Task<PagedResult<PurchaseBillSummaryDto>> ListAsync(string? status, Guid? vendorId, string? search, int page, int pageSize, CancellationToken ct);
    Task<PurchaseBillDto> GetAsync(Guid id, CancellationToken ct);
    Task<PurchaseBillDto> CreateAsync(UpsertPurchaseBillRequest req, CancellationToken ct);
    Task<PurchaseBillDto> UpdateAsync(Guid id, UpsertPurchaseBillRequest req, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<PurchaseBillDto> SubmitAsync(Guid id, CancellationToken ct);
    Task<PurchaseBillDto> CancelAsync(Guid id, CancellationToken ct);
    /// <summary>Accepted, not yet billed quantities of the vendor's inspected GRNs.</summary>
    Task<IReadOnlyList<BillableLineDto>> BillableAsync(Guid vendorId, CancellationToken ct);
}

/// <summary>
/// Purchase Bill (ROADMAP.md Phase 1): the vendor's tax invoice against accepted quantities of its inspected GRNs.
/// Draft → Submitted (goods_receipt_lines.billed_qty goes up, never above accepted) → Cancelled (back down).
/// Submit and cancel lock the bill, then each GRN in id order; GRN cancel and re-inspection refuse while a live bill
/// includes the GRN. Totals use <see cref="PurchaseOrderService.Totals"/> (same maths as the PO).
/// </summary>
public sealed class PurchaseBillService(ErpDbContext db, IStockPosting posting, ITenantContext tenant, TimeProvider clock)
    : IPurchaseBillService
{
    private const string NumberPrefix = "PB";
    private DateOnly Today => clock.BusinessDate();

    public async Task<PagedResult<PurchaseBillSummaryDto>> ListAsync(string? status, Guid? vendorId, string? search, int page, int pageSize,
        CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.PurchaseBills.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(b => b.Status == status);
        if (vendorId is not null) q = q.Where(b => b.VendorId == vendorId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = $"%{search.Trim()}%";
            q = q.Where(b => EF.Functions.ILike(b.Number, like) || EF.Functions.ILike(b.VendorInvoiceNo, like)
                             || EF.Functions.ILike(b.Vendor!.Name, like));
        }
        var total = await q.LongCountAsync(ct);
        var items = await q.OrderByDescending(b => b.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(b => new PurchaseBillSummaryDto(b.Id, b.Number, b.Status, b.BillDate, b.Vendor!.Name, b.VendorInvoiceNo,
                b.VendorInvoiceDate, b.DueDate, b.Lines.Count, b.GrandTotal, b.CreatedAt))
            .ToListAsync(ct);
        return new PagedResult<PurchaseBillSummaryDto>(items, page, pageSize, total);
    }

    public async Task<PurchaseBillDto> GetAsync(Guid id, CancellationToken ct)
    {
        var b = await db.PurchaseBills.AsNoTracking().Include(x => x.Vendor)
            .Include(x => x.Lines.OrderBy(l => l.LineNo)).ThenInclude(l => l.Product!).ThenInclude(p => p.Uom)
            .AsSplitQuery().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Purchase bill not found.");
        var grnLineIds = b.Lines.Select(l => l.GoodsReceiptLineId).ToList();
        var grnLines = await db.GoodsReceiptLines.AsNoTracking().Where(l => grnLineIds.Contains(l.Id))
            .Join(db.GoodsReceipts, l => l.GoodsReceiptId, g => g.Id, (l, g) => new { l.Id, l.AcceptedQty, l.BilledQty, g.Number })
            .ToDictionaryAsync(x => x.Id, ct);
        var poLineIds = b.Lines.Select(l => l.PurchaseOrderLineId).ToList();
        var poLines = await db.PurchaseOrderLines.AsNoTracking().Where(l => poLineIds.Contains(l.Id))
            .Join(db.PurchaseOrders, l => l.PurchaseOrderId, p => p.Id, (l, p) => new { l.Id, l.Rate, p.Number })
            .ToDictionaryAsync(x => x.Id, ct);
        var companyState = await db.Organizations.AsNoTracking().Where(o => o.Id == tenant.OrganizationId).Select(o => o.State)
            .FirstOrDefaultAsync(ct);
        var createdBy = await db.Users.AsNoTracking().Where(u => u.Id == b.CreatedByUserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        var debitNotes = await db.DebitNotes.AsNoTracking().Where(d => d.Lines.Any(l => l.SourceDocumentId == id && l.PurchaseBillLineId != null))
            .OrderBy(d => d.CreatedAt)
            .Select(d => new DocumentLinkDto(d.Id, d.Number, d.Status, d.NoteDate, d.GrandTotal, d.Reason))
            .ToListAsync(ct);
        var t = Totals(b.Lines, b);
        return new PurchaseBillDto(b.Id, b.Number, b.Status, b.VendorId, b.Vendor!.Name, b.VendorState, b.Vendor.TaxId, b.BillDate,
            b.VendorInvoiceNo, b.VendorInvoiceDate, b.DueDate, b.Remarks, b.GrossTotal, b.DiscountTotal, b.SubTotal, b.Freight,
            b.PackingForwarding, b.Insurance, t.Taxable, t.ChargesTax, b.TaxTotal, b.OtherCharges, b.RoundOff, b.GrandTotal,
            SalesInvoiceService.IsInterState(companyState, b.VendorState, b.VendorCountry), AmountInWords.Rupees(b.GrandTotal), createdBy, b.CreatedAt,
            b.SubmittedAt, b.CancelledAt,
            b.Lines.OrderBy(l => l.LineNo).Select(l =>
            {
                var gl = grnLines.GetValueOrDefault(l.GoodsReceiptLineId);
                var pl = poLines.GetValueOrDefault(l.PurchaseOrderLineId);
                return new PurchaseBillLineDto(l.Id, l.LineNo, l.GoodsReceiptLineId, l.GoodsReceiptId, gl?.Number ?? "", pl?.Number ?? "",
                    l.ProductId, l.Product!.Sku, l.Product.Name, l.Product.Uom?.Code, l.Product.HsnCode, gl?.AcceptedQty ?? 0,
                    gl?.BilledQty ?? 0, Math.Max(0, (gl?.AcceptedQty ?? 0) - (gl?.BilledQty ?? 0)), l.Quantity, pl?.Rate ?? 0, l.Rate,
                    l.DiscountPercent, l.TaxRate, l.Amount, l.TaxAmount, l.DebitedAmount);
            }).ToList(), debitNotes);
    }

    public async Task<IReadOnlyList<BillableLineDto>> BillableAsync(Guid vendorId, CancellationToken ct) =>
        await (from l in db.GoodsReceiptLines.AsNoTracking()
               join g in db.GoodsReceipts on l.GoodsReceiptId equals g.Id
               join pl in db.PurchaseOrderLines on l.PurchaseOrderLineId equals pl.Id
               where g.VendorId == vendorId && g.Status == DocStatus.Submitted && g.InspectionStatus == InspectionStatus.Inspected
                     && l.AcceptedQty > l.BilledQty
               orderby g.GrnDate, g.Number, l.LineNo
               select new BillableLineDto(l.Id, g.Id, g.Number, g.GrnDate, g.PurchaseOrder!.Number, l.ProductId, l.Product!.Sku,
                   l.Product.Name, l.Product.Uom!.Code, l.Product.HsnCode, l.AcceptedQty, l.BilledQty, l.AcceptedQty - l.BilledQty,
                   pl.Rate, pl.DiscountPercent, pl.TaxRate))
            .Take(500).ToListAsync(ct);

    public async Task<PurchaseBillDto> CreateAsync(UpsertPurchaseBillRequest req, CancellationToken ct)
    {
        var (vendor, lines) = await ValidateAsync(null, req, ct);
        var date = req.BillDate ?? Today;
        var id = await db.InTransactionAsync(async () =>
        {
            var b = new PurchaseBill
            {
                Id = Guid.NewGuid(), Number = await posting.NextFyNumberAsync(NumberPrefix, date, ct),
                CreatedByUserId = tenant.UserId, Status = DocStatus.Draft,
            };
            Apply(b, req, vendor, lines);
            db.PurchaseBills.Add(b);
            await db.SaveChangesAsync(ct);
            return b.Id;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<PurchaseBillDto> UpdateAsync(Guid id, UpsertPurchaseBillRequest req, CancellationToken ct)
    {
        var (vendor, lines) = await ValidateAsync(id, req, ct);
        await db.InTransactionAsync(async () =>
        {
            var b = await db.LockAsync<PurchaseBill>("purchase_bills", id, "Purchase bill not found.", ct);
            if (b.Status != DocStatus.Draft) throw new DomainException($"A {b.Status.ToLowerInvariant()} purchase bill can't be edited.");
            if (FinancialYear.StartYear(req.BillDate ?? Today) != FinancialYear.StartYear(b.BillDate))
                throw new DomainException($"The bill date must stay in financial year {FinancialYear.Label(b.BillDate)} (the number's year).");
            await db.PurchaseBillLines.Where(l => l.PurchaseBillId == id).ExecuteDeleteAsync(ct);
            Apply(b, req, vendor, lines);
            foreach (var line in b.Lines) { line.PurchaseBillId = id; db.PurchaseBillLines.Add(line); }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct) =>
        await db.InTransactionAsync(async () =>
        {
            var b = await db.LockAsync<PurchaseBill>("purchase_bills", id, "Purchase bill not found.", ct);
            if (b.Status != DocStatus.Draft) throw new DomainException("Only drafts can be deleted; cancel a submitted bill instead.");
            db.PurchaseBills.Remove(b);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    public async Task<PurchaseBillDto> SubmitAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var b = await db.LockAsync<PurchaseBill>("purchase_bills", id, "Purchase bill not found.", ct);
            if (b.Status != DocStatus.Draft) throw new DomainException($"This purchase bill is already {b.Status.ToLowerInvariant()}.");
            await EnsureInvoiceNotBookedAsync(b.Id, b.VendorId, b.VendorInvoiceNo, ct);
            await SnapshotVendorAsync(b, ct);
            var lines = await db.PurchaseBillLines.Where(l => l.PurchaseBillId == id).OrderBy(l => l.LineNo).ToListAsync(ct);
            var grnLines = await LockGrnsAsync(lines, ct);
            foreach (var l in lines)
            {
                var gl = grnLines[l.GoodsReceiptLineId];
                var left = gl.AcceptedQty - gl.BilledQty;
                if (l.Quantity > left)
                    throw new DomainException($"Only {Math.Max(0, left)} more of {gl.Product!.Sku} can be billed " +
                                              $"({gl.BilledQty} of {gl.AcceptedQty} accepted already billed).");
                gl.BilledQty += l.Quantity;
            }
            b.Status = DocStatus.Submitted;
            b.SubmittedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<PurchaseBillDto> CancelAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var b = await db.LockAsync<PurchaseBill>("purchase_bills", id, "Purchase bill not found.", ct);
            if (b.Status != DocStatus.Submitted) throw new DomainException("Only submitted purchase bills can be cancelled.");
            await db.EnsureNotSettledAsync(SettlementKind.PurchaseBill, id, ct);
            var dn = await db.DebitNotes.AsNoTracking()
                .Where(d => d.Status != DocStatus.Cancelled && d.Lines.Any(l => l.SourceDocumentId == id && l.PurchaseBillLineId != null))
                .Select(d => new { d.Number, d.Status }).FirstOrDefaultAsync(ct);
            if (dn is not null)
                throw new DomainException($"Debit note {dn.Number} ({dn.Status.ToLowerInvariant()}) is raised on this bill; " +
                                          $"{(dn.Status == DocStatus.Draft ? "delete" : "cancel")} it first.");
            var lines = await db.PurchaseBillLines.AsNoTracking().Where(l => l.PurchaseBillId == id).ToListAsync(ct);
            var grnLines = await LockGrnsAsync(lines, ct, checkState: false);
            foreach (var l in lines) grnLines[l.GoodsReceiptLineId].BilledQty = Math.Max(0, grnLines[l.GoodsReceiptLineId].BilledQty - l.Quantity);
            b.Status = DocStatus.Cancelled;
            b.CancelledAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    /// <summary>Locks the bill's GRNs in id order (so two bills can't deadlock) and loads their lines, tracked.</summary>
    private async Task<Dictionary<Guid, GoodsReceiptLine>> LockGrnsAsync(IEnumerable<PurchaseBillLine> lines, CancellationToken ct,
        bool checkState = true)
    {
        var grnIds = lines.Select(l => l.GoodsReceiptId).Distinct().OrderBy(x => x).ToList();
        foreach (var grnId in grnIds)
        {
            var g = await db.LockAsync<GoodsReceipt>("goods_receipts", grnId, "Goods received note not found.", ct);
            if (checkState) EnsureBillable(g);
        }
        return await db.GoodsReceiptLines.Include(l => l.Product).Where(l => grnIds.Contains(l.GoodsReceiptId)).ToDictionaryAsync(l => l.Id, ct);
    }

    private static void EnsureBillable(GoodsReceipt g)
    {
        if (g.Status != DocStatus.Submitted) throw new DomainException($"GRN {g.Number} is {g.Status.ToLowerInvariant()}.");
        if (g.InspectionStatus != InspectionStatus.Inspected) throw new DomainException($"GRN {g.Number} hasn't been inspected yet.");
    }

    /// <summary>One vendor invoice number can be booked once (cancelled bills don't count).</summary>
    private async Task EnsureInvoiceNotBookedAsync(Guid? id, Guid vendorId, string invoiceNo, CancellationToken ct)
    {
        var other = await db.PurchaseBills.AsNoTracking()
            .Where(b => b.VendorId == vendorId && b.Id != id && b.Status != DocStatus.Cancelled
                        && b.VendorInvoiceNo.ToUpper() == invoiceNo.ToUpper())
            .Select(b => b.Number).FirstOrDefaultAsync(ct);
        if (other is not null) throw new ConflictException($"Vendor invoice {invoiceNo} is already booked on {other}.");
    }

    private static (decimal Taxable, decimal ChargesTax) Totals(IEnumerable<PurchaseBillLine> lines, PurchaseBill b)
    {
        var t = PurchaseOrderService.Totals(lines.Select(l => (l.Amount, l.TaxAmount, l.TaxRate)).ToList(), b.Freight,
            b.PackingForwarding, b.Insurance, b.OtherCharges);
        return (t.Taxable, t.ChargesTax);
    }

    /// <summary>Copies the vendor's state and country onto the document (on save and again on submit): they decide CGST + SGST or IGST.</summary>
    private async Task SnapshotVendorAsync(PurchaseBill x, CancellationToken ct)
    {
        var v = await db.Vendors.AsNoTracking().Where(v => v.Id == x.VendorId).Select(v => new { v.State, v.Country }).SingleAsync(ct);
        (x.VendorState, x.VendorCountry) = (v.State, v.Country);
    }

    private void Apply(PurchaseBill b, UpsertPurchaseBillRequest req, Vendor vendor, Dictionary<Guid, GoodsReceiptLine> grnLines)
    {
        b.VendorId = vendor.Id;
        (b.VendorState, b.VendorCountry) = (vendor.State, vendor.Country);
        b.BillDate = req.BillDate ?? Today;
        b.VendorInvoiceNo = req.VendorInvoiceNo.Trim().ToUpperInvariant();
        b.VendorInvoiceDate = req.VendorInvoiceDate;
        b.DueDate = req.DueDate ?? (vendor.PaymentTermsDays > 0 ? req.VendorInvoiceDate.AddDays(vendor.PaymentTermsDays) : null);
        b.Remarks = string.IsNullOrWhiteSpace(req.Remarks) ? null : req.Remarks.Trim();
        (b.Freight, b.PackingForwarding, b.Insurance, b.OtherCharges) = (req.Freight, req.PackingForwarding, req.Insurance, req.OtherCharges);
        decimal gross = 0;
        b.Lines = req.Lines.Select((l, i) =>
        {
            var gl = grnLines[l.GoodsReceiptLineId];
            var (g, _, amount, tax) = Money.Line(l.Quantity, l.Rate, l.DiscountPercent, l.TaxRate);
            gross += g;
            return new PurchaseBillLine
            {
                LineNo = i + 1, GoodsReceiptLineId = gl.Id, GoodsReceiptId = gl.GoodsReceiptId, PurchaseOrderLineId = gl.PurchaseOrderLineId,
                ProductId = gl.ProductId, Quantity = l.Quantity, Rate = l.Rate, DiscountPercent = l.DiscountPercent, TaxRate = l.TaxRate,
                Amount = amount, TaxAmount = tax,
            };
        }).ToList();
        var t = PurchaseOrderService.Totals(b.Lines.Select(l => (l.Amount, l.TaxAmount, l.TaxRate)).ToList(), b.Freight,
            b.PackingForwarding, b.Insurance, b.OtherCharges);
        b.GrossTotal = gross;
        b.SubTotal = t.SubTotal;
        b.DiscountTotal = gross - t.SubTotal;
        b.TaxTotal = t.TaxTotal;
        (b.GrandTotal, b.RoundOff) = (t.GrandTotal, t.RoundOff);
    }

    /// <summary>Checks the request against the GRNs as they are now (submit checks the quantities again under the locks).</summary>
    private async Task<(Vendor Vendor, Dictionary<Guid, GoodsReceiptLine> Lines)> ValidateAsync(Guid? id, UpsertPurchaseBillRequest req,
        CancellationToken ct)
    {
        if (req.Lines.Count == 0) throw new DomainException("Bill at least one item.");
        if (req.Lines.GroupBy(l => l.GoodsReceiptLineId).Any(g => g.Count() > 1)) throw new DomainException("Each GRN line can appear only once.");
        if (string.IsNullOrWhiteSpace(req.VendorInvoiceNo)) throw new DomainException("Enter the vendor's invoice number.");
        var vendor = await db.Vendors.AsNoTracking().FirstOrDefaultAsync(v => v.Id == req.VendorId, ct)
                     ?? throw new NotFoundException("Vendor not found.");
        var billDate = req.BillDate ?? Today;
        if (billDate > Today) throw new DomainException("Bill date can't be in the future.");
        if (req.VendorInvoiceDate > billDate) throw new DomainException("The vendor's invoice can't be dated after the bill date.");
        if (req.DueDate is { } due && due < req.VendorInvoiceDate) throw new DomainException("Due date can't be before the invoice date.");
        await EnsureInvoiceNotBookedAsync(id, vendor.Id, req.VendorInvoiceNo.Trim(), ct);

        var ids = req.Lines.Select(l => l.GoodsReceiptLineId).ToList();
        var lines = await db.GoodsReceiptLines.AsNoTracking().Include(l => l.Product).Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
        if (lines.Count != ids.Count) throw new DomainException("A line doesn't belong to an accepted GRN of this vendor.");
        var grnIds = lines.Values.Select(l => l.GoodsReceiptId).Distinct().ToList();
        var grns = await db.GoodsReceipts.AsNoTracking().Where(g => grnIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, ct);
        foreach (var g in grns.Values)
        {
            if (g.VendorId != vendor.Id) throw new DomainException($"GRN {g.Number} is from another vendor.");
            EnsureBillable(g);
            if (billDate < g.GrnDate) throw new DomainException($"The bill date can't be before GRN {g.Number}'s date.");
        }
        foreach (var l in req.Lines)
        {
            var gl = lines[l.GoodsReceiptLineId];
            if (l.Quantity > gl.AcceptedQty - gl.BilledQty)
                throw new DomainException($"Only {Math.Max(0, gl.AcceptedQty - gl.BilledQty)} of {gl.Product!.Sku} on GRN " +
                                          $"{grns[gl.GoodsReceiptId].Number} are accepted and not yet billed.");
        }
        return (vendor, lines);
    }
}
