using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface IPurchaseOrderService
{
    Task<PagedResult<PurchaseOrderSummaryDto>> ListAsync(string? status, string? approval, Guid? vendorId, string? search,
        int page, int pageSize, CancellationToken ct);
    Task<PurchaseOrderDto> GetAsync(Guid id, CancellationToken ct);
    Task<PurchaseOrderDto> CreateAsync(UpsertPurchaseOrderRequest req, CancellationToken ct);
    Task<PurchaseOrderDto> UpdateAsync(Guid id, UpsertPurchaseOrderRequest req, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<PurchaseOrderDto> CancelAsync(Guid id, CancellationToken ct);
    Task<PurchaseOrderDto> ShortCloseAsync(Guid id, CancellationToken ct);
}

/// <summary>
/// Purchase Order (ROADMAP.md Phase 1). Approval: Pending → Authorized (by Planning › Authorisation) or Rejected
/// (edit and save again → Pending). Editable and deletable only until authorized. Status: Pending → Completed when every
/// line is received (GoodsReceiptService) | Short Closed (partly received, the rest won't come) | Cancelled (authorized,
/// nothing received yet). Neither close is allowed while a draft GRN exists.
/// Totals: lines after discount + freight + P&amp;F + insurance = taxable; GST per line, and on the charges at the highest
/// line rate; + other charges (not taxed); rounded to the rupee.
/// </summary>
public sealed class PurchaseOrderService(ErpDbContext db, IStockPosting posting, ITenantContext tenant, TimeProvider clock)
    : IPurchaseOrderService
{
    private const string NumberPrefix = "PO";
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<PagedResult<PurchaseOrderSummaryDto>> ListAsync(string? status, string? approval, Guid? vendorId, string? search,
        int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.PurchaseOrders.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.Status == status);
        if (!string.IsNullOrWhiteSpace(approval)) q = q.Where(p => p.ApprovalStatus == approval);
        if (vendorId is not null) q = q.Where(p => p.VendorId == vendorId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = $"%{search.Trim()}%";
            q = q.Where(p => EF.Functions.ILike(p.Number, like) || EF.Functions.ILike(p.Vendor!.Name, like)
                             || EF.Functions.ILike(p.VendorQuoteRef!, like));
        }
        var total = await q.LongCountAsync(ct);
        var items = await q.OrderByDescending(p => p.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new PurchaseOrderSummaryDto(p.Id, p.Number, p.PoType, p.Vendor!.Name, p.PoDate, p.DeliveryDate, p.Status,
                p.ApprovalStatus, p.Lines.Count, p.GrandTotal, p.Lines.Sum(l => l.Quantity), p.Lines.Sum(l => l.ReceivedQty), p.CreatedAt))
            .ToListAsync(ct);
        return new PagedResult<PurchaseOrderSummaryDto>(items, page, pageSize, total);
    }

    public async Task<PurchaseOrderDto> GetAsync(Guid id, CancellationToken ct)
    {
        var po = await db.PurchaseOrders.AsNoTracking().Include(p => p.Vendor)
            .Include(p => p.Lines.OrderBy(l => l.LineNo)).ThenInclude(l => l.Product!).ThenInclude(p => p.Uom)
            .AsSplitQuery().FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Purchase order not found.");
        var userIds = new[] { po.CreatedByUserId, po.ApprovedByUserId ?? Guid.Empty };
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var companyState = await db.Organizations.AsNoTracking().Where(o => o.Id == tenant.OrganizationId).Select(o => o.State)
            .SingleAsync(ct);
        var receipts = await db.GoodsReceipts.AsNoTracking().Where(g => g.PurchaseOrderId == id).OrderBy(g => g.CreatedAt)
            .Select(g => new DocumentLinkDto(g.Id, g.Number, g.Status, g.GrnDate, g.Lines.Sum(l => l.Quantity), g.VendorDocNo))
            .ToListAsync(ct);
        return ToDto(po, names, companyState, receipts);
    }

    public async Task<PurchaseOrderDto> CreateAsync(UpsertPurchaseOrderRequest req, CancellationToken ct)
    {
        var products = await ValidateAsync(null, req, ct);
        var poDate = req.PoDate ?? Today;
        var id = await db.InTransactionAsync(async () =>
        {
            var po = new PurchaseOrder
            {
                Id = Guid.NewGuid(), Number = await posting.NextFyNumberAsync(NumberPrefix, poDate, ct),
                CreatedByUserId = tenant.UserId, Status = PurchaseOrderStatus.Pending, ApprovalStatus = ApprovalStatus.Pending,
            };
            Apply(po, req, products);
            db.PurchaseOrders.Add(po);
            await db.SaveChangesAsync(ct);
            return po.Id;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<PurchaseOrderDto> UpdateAsync(Guid id, UpsertPurchaseOrderRequest req, CancellationToken ct)
    {
        var products = await ValidateAsync(id, req, ct);
        await db.InTransactionAsync(async () =>
        {
            // Locked so an approval can't land between the check and the save (approving locks the row too).
            var po = await db.LockAsync<PurchaseOrder>("purchase_orders", id, "Purchase order not found.", ct);
            EnsureEditable(po, "edited");
            var newDate = req.PoDate ?? Today;
            if (FinancialYear.StartYear(newDate) != FinancialYear.StartYear(po.PoDate))
                throw new DomainException($"The P.O. date must stay in financial year {FinancialYear.Label(po.PoDate)} (the number's year).");
            await db.PurchaseOrderLines.Where(l => l.PurchaseOrderId == id).ExecuteDeleteAsync(ct);
            Apply(po, req, products);
            foreach (var line in po.Lines) { line.PurchaseOrderId = id; db.PurchaseOrderLines.Add(line); }
            // Saving a rejected order sends it for approval again.
            if (po.ApprovalStatus == ApprovalStatus.Rejected)
                (po.ApprovalStatus, po.ApprovedByUserId, po.ApprovedAt) = (ApprovalStatus.Pending, null, null);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct) =>
        await db.InTransactionAsync(async () =>
        {
            var po = await db.LockAsync<PurchaseOrder>("purchase_orders", id, "Purchase order not found.", ct);
            EnsureEditable(po, "deleted");
            db.PurchaseOrders.Remove(po);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    public async Task<PurchaseOrderDto> CancelAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var po = await db.LockAsync<PurchaseOrder>("purchase_orders", id, "Purchase order not found.", ct);
            if (po.ApprovalStatus != ApprovalStatus.Authorized)
                throw new DomainException("Only authorized orders are cancelled; delete an unauthorized one instead.");
            if (po.Status != PurchaseOrderStatus.Pending) throw new DomainException($"This order is already {po.Status.ToLowerInvariant()}.");
            if (await db.PurchaseOrderLines.AnyAsync(l => l.PurchaseOrderId == id && l.ReceivedQty > 0, ct))
                throw new DomainException("Material has been received against this order; short-close it instead.");
            await EnsureNoDraftReceiptsAsync(id, ct);
            var challan = await db.SubcontractChallans.Where(c => c.PurchaseOrderId == id && c.Status != DocStatus.Cancelled)
                .Select(c => new { c.Number, c.Status }).FirstOrDefaultAsync(ct);
            if (challan is not null)
                throw new DomainException(challan.Status == DocStatus.Draft
                    ? $"Delete draft subcontract challan {challan.Number} first."
                    : $"Material went out on subcontract challan {challan.Number}; cancel it first, or short-close the order.");
            po.Status = PurchaseOrderStatus.Cancelled;
            po.ClosedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    /// <summary>Closes a partly received order: what is still pending won't come. GRNs lock the PO too, so none slips in.</summary>
    public async Task<PurchaseOrderDto> ShortCloseAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var po = await db.LockAsync<PurchaseOrder>("purchase_orders", id, "Purchase order not found.", ct);
            if (po.ApprovalStatus != ApprovalStatus.Authorized || po.Status != PurchaseOrderStatus.Pending)
                throw new DomainException("Only authorized orders that are still pending can be short-closed.");
            if (!await db.PurchaseOrderLines.AnyAsync(l => l.PurchaseOrderId == id && l.ReceivedQty > 0, ct))
                throw new DomainException("Nothing has been received yet; cancel the order instead.");
            await EnsureNoDraftReceiptsAsync(id, ct);
            po.Status = PurchaseOrderStatus.ShortClosed;
            po.ClosedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    /// <summary>A draft GRN could never be submitted once the order is closed: make the user decide about it first.</summary>
    private async Task EnsureNoDraftReceiptsAsync(Guid id, CancellationToken ct)
    {
        var draft = await db.GoodsReceipts.Where(g => g.PurchaseOrderId == id && g.Status == DocStatus.Draft)
            .Select(g => g.Number).FirstOrDefaultAsync(ct);
        if (draft is not null) throw new DomainException($"Submit or delete draft GRN {draft} first.");
        var challan = await db.SubcontractChallans.Where(c => c.PurchaseOrderId == id && c.Status == DocStatus.Draft)
            .Select(c => c.Number).FirstOrDefaultAsync(ct);
        if (challan is not null) throw new DomainException($"Submit or delete draft subcontract challan {challan} first.");
    }

    private static void EnsureEditable(PurchaseOrder po, string verb)
    {
        if (po.ApprovalStatus == ApprovalStatus.Authorized)
            throw new DomainException($"An authorized order can't be {verb}.");
        if (po.Status != PurchaseOrderStatus.Pending)
            throw new DomainException($"A {po.Status.ToLowerInvariant()} order can't be {verb}.");
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private void Apply(PurchaseOrder po, UpsertPurchaseOrderRequest req, IReadOnlyDictionary<Guid, Product> products)
    {
        po.VendorId = req.VendorId;
        po.PoType = req.PoType;
        po.PoDate = req.PoDate ?? Today;
        po.DeliveryDate = req.DeliveryDate;
        po.VendorQuoteRef = Clean(req.VendorQuoteRef);
        po.PaymentTerms = Clean(req.PaymentTerms);
        po.DeliveryTerms = Clean(req.DeliveryTerms);
        po.Remarks = Clean(req.Remarks);
        (po.Freight, po.PackingForwarding, po.Insurance, po.OtherCharges) =
            (Money.R2(req.Freight), Money.R2(req.PackingForwarding), Money.R2(req.Insurance), Money.R2(req.OtherCharges));

        var gross = 0m;
        po.Lines = req.Lines.Select((l, i) =>
        {
            var taxRate = l.TaxRate ?? products[l.ProductId].TaxRate;
            var (lineGross, _, amount, tax) = Money.Line(l.Quantity, l.Rate, l.DiscountPercent, taxRate);
            gross += lineGross;
            return new PurchaseOrderLine
            {
                LineNo = i + 1, ProductId = l.ProductId, Quantity = l.Quantity, Rate = l.Rate, DiscountPercent = l.DiscountPercent,
                TaxRate = taxRate, Amount = amount, TaxAmount = tax, DueDate = l.DueDate ?? req.DeliveryDate,
            };
        }).ToList();

        var t = Totals(TaxLines(po.Lines), po.Freight, po.PackingForwarding, po.Insurance, po.OtherCharges);
        po.GrossTotal = gross;
        po.SubTotal = t.SubTotal;
        po.DiscountTotal = gross - t.SubTotal;
        po.TaxTotal = t.TaxTotal;
        (po.GrandTotal, po.RoundOff) = (t.GrandTotal, t.RoundOff);
    }

    private static List<(decimal, decimal, decimal)> TaxLines(IEnumerable<PurchaseOrderLine> lines) =>
        lines.Select(l => (l.Amount, l.TaxAmount, l.TaxRate)).ToList();

    /// <summary>
    /// Totals from lines and charges (also used to show the charges' GST on read). Shared by purchase orders and purchase
    /// bills; <c>poTotals</c> on the web does the same maths.
    /// </summary>
    internal static (decimal SubTotal, decimal Taxable, decimal ChargesTax, decimal TaxTotal, decimal GrandTotal, decimal RoundOff) Totals(
        IReadOnlyCollection<(decimal Amount, decimal TaxAmount, decimal TaxRate)> lines, decimal freight, decimal pf, decimal insurance,
        decimal other)
    {
        var sub = lines.Sum(l => l.Amount);
        var charges = freight + pf + insurance;
        var chargesTax = Money.R2(charges * (lines.Count == 0 ? 0 : lines.Max(l => l.TaxRate)) / 100);
        var tax = lines.Sum(l => l.TaxAmount) + chargesTax;
        var (grand, roundOff) = Money.RoundToRupee(sub + charges + tax + other);
        return (sub, sub + charges, chargesTax, tax, grand, roundOff);
    }

    private async Task<Dictionary<Guid, Product>> ValidateAsync(Guid? id, UpsertPurchaseOrderRequest req, CancellationToken ct)
    {
        if (!PurchaseOrderType.All.Contains(req.PoType)) throw new DomainException("Order type must be Purchase or Subcontract.");
        if (req.Lines.Count == 0) throw new DomainException("Add at least one item.");
        if (req.Lines.GroupBy(l => l.ProductId).Any(g => g.Count() > 1)) throw new DomainException("Each item can appear only once.");
        var poDate = req.PoDate ?? Today;
        if (poDate > Today) throw new DomainException("P.O. date can't be in the future.");
        if (req.DeliveryDate is { } d && d < poDate) throw new DomainException("Delivery date can't be before the P.O. date.");
        if (req.Lines.Any(l => l.DueDate is { } due && due < poDate)) throw new DomainException("A due date can't be before the P.O. date.");
        if (!await db.Vendors.AnyAsync(v => v.Id == req.VendorId, ct)) throw new NotFoundException("Vendor not found.");

        var ids = req.Lines.Select(l => l.ProductId).ToList();
        var products = await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        if (products.Count != ids.Count) throw new NotFoundException("One or more items not found.");
        if (products.Values.FirstOrDefault(p => !p.IsActive) is { } inactive) throw new DomainException($"Item {inactive.Sku} is inactive.");
        return products;
    }

    private static PurchaseOrderDto ToDto(PurchaseOrder p, IReadOnlyDictionary<Guid, string> names, string? companyState,
        IReadOnlyList<DocumentLinkDto> receipts)
    {
        var t = Totals(TaxLines(p.Lines), p.Freight, p.PackingForwarding, p.Insurance, p.OtherCharges);
        return new(p.Id, p.Number, p.PoType, p.VendorId, p.Vendor!.Name, p.Vendor.State, p.Vendor.TaxId, p.PoDate, p.DeliveryDate,
            p.VendorQuoteRef, p.PaymentTerms, p.DeliveryTerms, p.Remarks, p.Status, p.ApprovalStatus,
            p.ApprovedByUserId is { } a ? names.GetValueOrDefault(a) : null, p.ApprovedAt, p.ApprovalRemarks,
            p.GrossTotal, p.DiscountTotal, p.SubTotal, p.Freight, p.PackingForwarding, p.Insurance, t.Taxable, t.ChargesTax, p.TaxTotal,
            p.OtherCharges, p.RoundOff, p.GrandTotal, SalesInvoiceService.IsInterState(companyState, p.Vendor.State),
            AmountInWords.Rupees(p.GrandTotal), names.GetValueOrDefault(p.CreatedByUserId), p.CreatedAt, p.ClosedAt,
            p.Lines.OrderBy(l => l.LineNo).Select(l => new PurchaseOrderLineDto(l.Id, l.LineNo, l.ProductId, l.Product!.Sku,
                l.Product.Name, l.Product.Uom?.Code, l.Product.HsnCode, l.Quantity, l.Rate, l.DiscountPercent, l.TaxRate, l.Amount,
                l.TaxAmount, l.DueDate, l.ReceivedQty, Math.Max(0, l.Quantity - l.ReceivedQty))).ToList(), receipts);
    }
}
