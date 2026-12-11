using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface IQuotationService
{
    Task<PagedResult<QuotationSummaryDto>> ListAsync(string? status, string? approval, Guid? customerId, string? search, int page,
        int pageSize, CancellationToken ct);
    Task<QuotationDto> GetAsync(Guid id, CancellationToken ct);
    Task<QuotationDto> CreateAsync(UpsertQuotationRequest req, CancellationToken ct);
    Task<QuotationDto> UpdateAsync(Guid id, UpsertQuotationRequest req, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<QuotationDto> MarkLostAsync(Guid id, string reason, CancellationToken ct);
}

/// <summary>
/// Sales Quotation (ROADMAP.md Phase 2): Open while being prepared and sent; editable and deletable until authorized in
/// Planning › Authorisation (<see cref="ApprovalService"/> type "quotation"); an authorized, open quotation is turned
/// into a Customer P.O. (<see cref="CustomerPoService"/> marks it Won under this row's lock) or marked Lost.
/// </summary>
public sealed class QuotationService(ErpDbContext db, IStockPosting posting, ITenantContext tenant, TimeProvider clock) : IQuotationService
{
    private const string NumberPrefix = "QT";
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<PagedResult<QuotationSummaryDto>> ListAsync(string? status, string? approval, Guid? customerId, string? search,
        int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var today = Today;
        var q = db.SalesQuotations.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
        if (!string.IsNullOrWhiteSpace(approval)) q = q.Where(x => x.ApprovalStatus == approval);
        if (customerId is not null) q = q.Where(x => x.CustomerId == customerId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = $"%{search.Trim()}%";
            q = q.Where(x => EF.Functions.ILike(x.Number, like) || EF.Functions.ILike(x.Customer!.Name, like)
                             || (x.EnquiryRef != null && EF.Functions.ILike(x.EnquiryRef, like)));
        }
        var total = await q.LongCountAsync(ct);
        var items = await q.OrderByDescending(x => x.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new QuotationSummaryDto(x.Id, x.Number, x.Customer!.Name, x.QuoteDate, x.ValidUntil, x.EnquiryRef, x.Status,
                x.ApprovalStatus, x.Status == QuotationStatus.Open && x.ValidUntil != null && x.ValidUntil < today, x.Lines.Count,
                x.GrandTotal, x.CreatedAt))
            .ToListAsync(ct);
        return new PagedResult<QuotationSummaryDto>(items, page, pageSize, total);
    }

    public async Task<QuotationDto> GetAsync(Guid id, CancellationToken ct)
    {
        var x = await db.SalesQuotations.AsNoTracking().Include(q => q.Customer).Include(q => q.Enquiry)
            .Include(q => q.Lines.OrderBy(l => l.LineNo)).ThenInclude(l => l.Product!).ThenInclude(p => p.Uom)
            .AsSplitQuery().FirstOrDefaultAsync(q => q.Id == id, ct) ?? throw new NotFoundException("Quotation not found.");
        var userIds = new[] { x.CreatedByUserId, x.ApprovedByUserId ?? Guid.Empty };
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var pos = await db.CustomerPos.AsNoTracking().Where(p => p.QuotationId == id).OrderBy(p => p.CreatedAt)
            .Select(p => new DocumentLinkDto(p.Id, p.Number, p.Status, p.PoDate, p.GrandTotal, p.CustomerPoNo)).ToListAsync(ct);
        return new QuotationDto(x.Id, x.Number, x.CustomerId, x.Customer!.Name, x.QuoteDate, x.ValidUntil, x.EnquiryRef, x.PaymentTerms,
            x.DeliveryTerms, x.Remarks, x.Status, x.LostReason, x.ApprovalStatus,
            x.ApprovedByUserId is { } a ? names.GetValueOrDefault(a) : null, x.ApprovedAt, x.ApprovalRemarks, x.SubTotal, x.TaxTotal,
            x.GrandTotal, x.Status == QuotationStatus.Open && x.ValidUntil is { } v && v < Today, names.GetValueOrDefault(x.CreatedByUserId),
            x.CreatedAt, x.ClosedAt,
            x.Lines.OrderBy(l => l.LineNo).Select(l => new QuotationLineDto(l.Id, l.LineNo, l.ProductId, l.Product!.Sku, l.Product.Name,
                l.Product.Uom?.Code, l.Product.HsnCode, l.Quantity, l.Rate, l.TaxRate, l.Amount, l.TaxAmount)).ToList(),
            pos, x.EnquiryId, x.Enquiry?.Number);
    }

    public async Task<QuotationDto> CreateAsync(UpsertQuotationRequest req, CancellationToken ct)
    {
        var products = await ValidateAsync(req, ct);
        var date = req.QuoteDate ?? Today;
        var id = await db.InTransactionAsync(async () =>
        {
            var x = new SalesQuotation
            {
                Id = Guid.NewGuid(), Number = await posting.NextFyNumberAsync(NumberPrefix, date, ct), CreatedByUserId = tenant.UserId,
            };
            Apply(x, req, products);
            if (req.EnquiryId is { } enquiryId) await QuoteEnquiryAsync(x, enquiryId, ct);
            db.SalesQuotations.Add(x);
            await db.SaveChangesAsync(ct);
            return x.Id;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<QuotationDto> UpdateAsync(Guid id, UpsertQuotationRequest req, CancellationToken ct)
    {
        var products = await ValidateAsync(req, ct);
        await db.InTransactionAsync(async () =>
        {
            var x = await db.LockAsync<SalesQuotation>("sales_quotations", id, "Quotation not found.", ct);
            EnsureEditable(x, "edited");
            if (req.EnquiryId is { } e && e != x.EnquiryId) throw new DomainException("A quotation's enquiry can't change.");
            if (x.EnquiryId is not null && req.CustomerId != x.CustomerId)
                throw new DomainException("A quotation made from an enquiry stays with the enquiry's customer.");
            if (FinancialYear.StartYear(req.QuoteDate ?? Today) != FinancialYear.StartYear(x.QuoteDate))
                throw new DomainException($"The date must stay in financial year {FinancialYear.Label(x.QuoteDate)} (the number's year).");
            await db.SalesQuotationLines.Where(l => l.SalesQuotationId == id).ExecuteDeleteAsync(ct);
            Apply(x, req, products);
            foreach (var line in x.Lines) { line.SalesQuotationId = id; db.SalesQuotationLines.Add(line); }
            // A rejected quotation goes back for approval once it has been changed.
            if (x.ApprovalStatus == ApprovalStatus.Rejected) x.ApprovalStatus = ApprovalStatus.Pending;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct) =>
        await db.InTransactionAsync(async () =>
        {
            var enquiryId = await db.SalesQuotations.Where(q => q.Id == id).Select(q => q.EnquiryId).FirstOrDefaultAsync(ct);
            // Lock order enquiry, then quotation (as on create).
            var enquiry = enquiryId is { } eid
                ? await db.LockAsync<CustomerEnquiry>("customer_enquiries", eid, "Enquiry not found.", ct) : null;
            var x = await db.LockAsync<SalesQuotation>("sales_quotations", id, "Quotation not found.", ct);
            EnsureEditable(x, "deleted");
            db.SalesQuotations.Remove(x);
            // The enquiry is open again when no other quotation was made from it.
            if (enquiry is { Status: EnquiryStatus.Quoted } && !await db.SalesQuotations.AnyAsync(q => q.EnquiryId == enquiry.Id && q.Id != id, ct))
            {
                enquiry.Status = EnquiryStatus.Open;
                enquiry.ClosedAt = null;
            }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    /// <summary>The enquiry the new quotation answers: open, found feasible, same customer; it becomes Quoted (under its lock).</summary>
    private async Task QuoteEnquiryAsync(SalesQuotation x, Guid enquiryId, CancellationToken ct)
    {
        var e = await db.LockAsync<CustomerEnquiry>("customer_enquiries", enquiryId, "Enquiry not found.", ct);
        if (e.CustomerId != x.CustomerId) throw new DomainException($"Enquiry {e.Number} is from another customer.");
        if (e.Status != EnquiryStatus.Open) throw new DomainException($"Enquiry {e.Number} is already {e.Status.ToLowerInvariant()}.");
        if (e.Feasibility != FeasibilityResult.Feasible)
            throw new DomainException($"Enquiry {e.Number} has to be found feasible before it is quoted (feasibility: {e.Feasibility.ToLowerInvariant()}).");
        e.Status = EnquiryStatus.Quoted;
        e.ClosedAt = clock.GetUtcNow().UtcDateTime;
        x.EnquiryId = e.Id;
        x.EnquiryRef ??= e.CustomerRef ?? e.Number;
    }

    public async Task<QuotationDto> MarkLostAsync(Guid id, string reason, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var x = await db.LockAsync<SalesQuotation>("sales_quotations", id, "Quotation not found.", ct);
            if (x.Status != QuotationStatus.Open) throw new DomainException($"This quotation is already {x.Status.ToLowerInvariant()}.");
            x.Status = QuotationStatus.Lost;
            x.LostReason = reason.Trim();
            x.ClosedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    private static void EnsureEditable(SalesQuotation x, string verb)
    {
        if (x.Status != QuotationStatus.Open) throw new DomainException($"A {x.Status.ToLowerInvariant()} quotation can't be {verb}.");
        if (x.ApprovalStatus == ApprovalStatus.Authorized) throw new DomainException($"An authorized quotation can't be {verb}.");
    }

    private void Apply(SalesQuotation x, UpsertQuotationRequest req, IReadOnlyDictionary<Guid, Product> products)
    {
        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        x.CustomerId = req.CustomerId;
        x.QuoteDate = req.QuoteDate ?? Today;
        x.ValidUntil = req.ValidUntil;
        x.EnquiryRef = Clean(req.EnquiryRef);
        x.PaymentTerms = Clean(req.PaymentTerms);
        x.DeliveryTerms = Clean(req.DeliveryTerms);
        x.Remarks = Clean(req.Remarks);
        x.Lines = req.Lines.Select((l, i) =>
        {
            var taxRate = l.TaxRate ?? products[l.ProductId].TaxRate;
            var (_, _, amount, tax) = Money.Line(l.Quantity, l.Rate, 0, taxRate);
            return new SalesQuotationLine
            {
                LineNo = i + 1, ProductId = l.ProductId, Quantity = l.Quantity, Rate = l.Rate, TaxRate = taxRate, Amount = amount, TaxAmount = tax,
            };
        }).ToList();
        x.SubTotal = x.Lines.Sum(l => l.Amount);
        x.TaxTotal = x.Lines.Sum(l => l.TaxAmount);
        x.GrandTotal = x.SubTotal + x.TaxTotal;
    }

    private async Task<Dictionary<Guid, Product>> ValidateAsync(UpsertQuotationRequest req, CancellationToken ct)
    {
        if (req.Lines.Count == 0) throw new DomainException("Add at least one item.");
        if (req.Lines.GroupBy(l => l.ProductId).Any(g => g.Count() > 1)) throw new DomainException("Each item can appear only once.");
        var date = req.QuoteDate ?? Today;
        if (date > Today) throw new DomainException("The quotation date can't be in the future.");
        if (req.ValidUntil is { } v && v < date) throw new DomainException("Valid until can't be before the quotation date.");
        if (!await db.Customers.AnyAsync(c => c.Id == req.CustomerId, ct)) throw new NotFoundException("Customer not found.");
        var ids = req.Lines.Select(l => l.ProductId).ToList();
        var products = await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        if (products.Count != ids.Count) throw new NotFoundException("One or more items not found.");
        if (products.Values.FirstOrDefault(p => !p.IsActive) is { } inactive) throw new DomainException($"Item {inactive.Sku} is inactive.");
        return products;
    }
}
