using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface IProformaInvoiceService
{
    Task<PagedResult<ProformaInvoiceSummaryDto>> ListAsync(string? status, Guid? customerPoId, string? search, int page, int pageSize,
        CancellationToken ct);
    Task<ProformaInvoiceDto> GetAsync(Guid id, CancellationToken ct);
    Task<ProformaInvoiceDto> CreateAsync(UpsertProformaInvoiceRequest req, CancellationToken ct);
    Task<ProformaInvoiceDto> UpdateAsync(Guid id, UpsertProformaInvoiceRequest req, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<ProformaInvoiceDto> SubmitAsync(Guid id, CancellationToken ct);
    Task<ProformaInvoiceDto> CancelAsync(Guid id, CancellationToken ct);
}

/// <summary>
/// Proforma Invoice (<see cref="ProformaInvoice"/>): Draft → Submitted ("Issued") → Cancelled, against a confirmed Customer
/// P.O.; quantities up to what each P.O. line still has to invoice, at the P.O. rate and GST. Nothing else changes, so only
/// the proforma row is locked. A P.O. with a draft or issued proforma can't be cancelled (<see cref="CustomerPoService"/>).
/// </summary>
public sealed class ProformaInvoiceService(ErpDbContext db, IStockPosting posting, ITenantContext tenant, TimeProvider clock)
    : IProformaInvoiceService
{
    private const string NumberPrefix = "PI";
    private DateOnly Today => clock.BusinessDate();

    public async Task<PagedResult<ProformaInvoiceSummaryDto>> ListAsync(string? status, Guid? customerPoId, string? search, int page,
        int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var today = Today;
        var q = db.ProformaInvoices.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
        if (customerPoId is not null) q = q.Where(x => x.CustomerPoId == customerPoId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = $"%{search.Trim()}%";
            q = q.Where(x => EF.Functions.ILike(x.Number, like) || EF.Functions.ILike(x.CustomerPo!.Number, like)
                             || EF.Functions.ILike(x.CustomerPo!.CustomerPoNo, like) || EF.Functions.ILike(x.Customer!.Name, like));
        }
        var total = await q.LongCountAsync(ct);
        var items = await q.OrderByDescending(x => x.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new ProformaInvoiceSummaryDto(x.Id, x.Number, x.Status, x.ProformaDate, x.ValidUntil,
                x.Status == DocStatus.Submitted && x.ValidUntil != null && x.ValidUntil < today,
                x.CustomerPo!.Number, x.Customer!.Name, x.GrandTotal, x.AdvanceAmount, x.CreatedAt))
            .ToListAsync(ct);
        return new PagedResult<ProformaInvoiceSummaryDto>(items, page, pageSize, total);
    }

    public async Task<ProformaInvoiceDto> GetAsync(Guid id, CancellationToken ct)
    {
        var x = await db.ProformaInvoices.AsNoTracking().Include(p => p.CustomerPo).Include(p => p.Customer)
            .Include(p => p.Lines.OrderBy(l => l.LineNo)).ThenInclude(l => l.Product!).ThenInclude(p => p.Uom)
            .AsSplitQuery().FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Proforma invoice not found.");
        var poLineIds = x.Lines.Select(l => l.CustomerPoLineId).ToList();
        var toInvoice = await db.CustomerPoLines.AsNoTracking().Where(l => poLineIds.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, l => l.Quantity - l.InvoicedQty, ct);
        var company = await db.Organizations.AsNoTracking().Where(o => o.Id == tenant.OrganizationId)
            .Select(o => new CompanyDto(o.Name, o.Address, o.State, o.Phone, o.Email, o.TaxId, o.City, o.PostalCode)).SingleAsync(ct);
        var createdBy = await db.Users.AsNoTracking().Where(u => u.Id == x.CreatedByUserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        var lines = x.Lines.OrderBy(l => l.LineNo).Select(l => new ProformaInvoiceLineDto(l.LineNo, l.CustomerPoLineId, l.ProductId,
            l.Product!.Sku, l.Product.Name, l.Product.Uom?.Code, l.HsnCode, l.Quantity, l.Rate, l.TaxRate, l.Amount, l.TaxAmount,
            l.Amount + l.TaxAmount, toInvoice.GetValueOrDefault(l.CustomerPoLineId))).ToList();
        return new ProformaInvoiceDto(x.Id, x.Number, x.Status, x.ProformaDate, x.ValidUntil,
            x.Status == DocStatus.Submitted && x.ValidUntil < Today,
            x.CustomerPoId, x.CustomerPo!.Number, x.CustomerPo.CustomerPoNo, x.CustomerId, x.Customer!.Name,
            x.BillingName, x.BillingAddress, x.BillingTaxId, x.BillingState, x.PaymentTerms, x.Remarks,
            x.SubTotal, x.TaxTotal, x.RoundOff, x.GrandTotal, x.AdvancePercent, x.AdvanceAmount,
            SalesInvoiceService.IsInterState(company.State, x.BillingState, x.BillingCountry), AmountInWords.Rupees(x.GrandTotal),
            x.Lines.GroupBy(l => l.TaxRate).OrderBy(g => g.Key).Select(g => new TaxSummaryRow(g.Key, g.Sum(l => l.Amount), g.Sum(l => l.TaxAmount))).ToList(),
            company, createdBy, x.CreatedAt, x.SubmittedAt, x.CancelledAt, lines);
    }

    public async Task<ProformaInvoiceDto> CreateAsync(UpsertProformaInvoiceRequest req, CancellationToken ct)
    {
        var v = await ValidateAsync(req, ct);
        var date = req.ProformaDate ?? Today;
        var id = await db.InTransactionAsync(async () =>
        {
            var x = new ProformaInvoice
            {
                Id = Guid.NewGuid(), Number = await posting.NextFyNumberAsync(NumberPrefix, date, ct),
                CreatedByUserId = tenant.UserId, Status = DocStatus.Draft,
            };
            Apply(x, req, v);
            db.ProformaInvoices.Add(x);
            await db.SaveChangesAsync(ct);
            return x.Id;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<ProformaInvoiceDto> UpdateAsync(Guid id, UpsertProformaInvoiceRequest req, CancellationToken ct)
    {
        var v = await ValidateAsync(req, ct);
        await db.InTransactionAsync(async () =>
        {
            var x = await db.LockAsync<ProformaInvoice>("proforma_invoices", id, "Proforma invoice not found.", ct);
            if (x.Status != DocStatus.Draft) throw new DomainException("Only a draft proforma invoice can be edited.");
            if (FinancialYear.StartYear(req.ProformaDate ?? Today) != FinancialYear.StartYear(x.ProformaDate))
                throw new DomainException($"The date must stay in financial year {FinancialYear.Label(x.ProformaDate)} (the number's year).");
            await db.ProformaInvoiceLines.Where(l => l.ProformaInvoiceId == id).ExecuteDeleteAsync(ct);
            Apply(x, req, v);
            foreach (var line in x.Lines) { line.ProformaInvoiceId = id; db.ProformaInvoiceLines.Add(line); }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct) =>
        await db.InTransactionAsync(async () =>
        {
            var x = await db.LockAsync<ProformaInvoice>("proforma_invoices", id, "Proforma invoice not found.", ct);
            if (x.Status != DocStatus.Draft) throw new DomainException("Only drafts can be deleted; cancel an issued proforma invoice instead.");
            db.ProformaInvoices.Remove(x);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    /// <summary>Issues it: checks the P.O. and quantities again and copies the customer's billing details as they are now.</summary>
    public async Task<ProformaInvoiceDto> SubmitAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var x = await db.LockAsync<ProformaInvoice>("proforma_invoices", id, "Proforma invoice not found.", ct);
            if (x.Status != DocStatus.Draft) throw new DomainException($"This proforma invoice is already {Shown(x.Status)}.");
            var po = await db.CustomerPos.AsNoTracking().Include(p => p.Lines).Include(p => p.Customer)
                .FirstAsync(p => p.Id == x.CustomerPoId, ct);
            EnsureConfirmed(po);
            var lines = await db.ProformaInvoiceLines.AsNoTracking().Where(l => l.ProformaInvoiceId == id).ToListAsync(ct);
            foreach (var l in lines)
            {
                var pl = po.Lines.Single(p => p.Id == l.CustomerPoLineId);
                if (l.Quantity > pl.Quantity - pl.InvoicedQty)
                    throw new DomainException($"Line {l.LineNo}: only {pl.Quantity - pl.InvoicedQty} left to invoice on P.O. {po.Number}.");
            }
            Snapshot(x, po.Customer!);
            x.Status = DocStatus.Submitted;
            x.SubmittedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<ProformaInvoiceDto> CancelAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var x = await db.LockAsync<ProformaInvoice>("proforma_invoices", id, "Proforma invoice not found.", ct);
            if (x.Status != DocStatus.Submitted) throw new DomainException("Only issued proforma invoices can be cancelled; delete a draft.");
            x.Status = DocStatus.Cancelled;
            x.CancelledAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    private static string Shown(string status) => status == DocStatus.Submitted ? "issued" : status.ToLowerInvariant();

    private static void EnsureConfirmed(CustomerPo po)
    {
        if (po.Status != CustomerPoStatus.Confirmed)
            throw new DomainException($"P.O. {po.Number} is {po.Status.ToLowerInvariant()}; a proforma invoice needs a confirmed P.O.");
        CustomerPoRules.EnsureReleased(po);
    }

    private static void Snapshot(ProformaInvoice x, Customer c)
    {
        x.BillingName = c.Name;
        x.BillingAddress = SalesInvoiceService.PostalAddress(c);
        x.BillingTaxId = c.TaxId;
        x.BillingState = c.State;
        x.BillingCountry = c.Country;
    }

    private sealed record Validated(CustomerPo Po, Dictionary<Guid, CustomerPoLine> PoLines);

    private void Apply(ProformaInvoice x, UpsertProformaInvoiceRequest req, Validated v)
    {
        x.CustomerPoId = v.Po.Id;
        x.CustomerId = v.Po.CustomerId;
        x.ProformaDate = req.ProformaDate ?? Today;
        x.ValidUntil = req.ValidUntil;
        x.PaymentTerms = string.IsNullOrWhiteSpace(req.PaymentTerms) ? null : req.PaymentTerms.Trim();
        x.Remarks = string.IsNullOrWhiteSpace(req.Remarks) ? null : req.Remarks.Trim();
        Snapshot(x, v.Po.Customer!);
        x.Lines = req.Lines.Select((l, i) =>
        {
            var pl = v.PoLines[l.CustomerPoLineId];
            var (_, _, amount, tax) = Money.Line(l.Quantity, pl.Rate, 0, pl.TaxRate);
            return new ProformaInvoiceLine
            {
                LineNo = i + 1, CustomerPoLineId = pl.Id, ProductId = pl.ProductId, HsnCode = pl.Product!.HsnCode, Quantity = l.Quantity,
                Rate = pl.Rate, TaxRate = pl.TaxRate, Amount = amount, TaxAmount = tax,
            };
        }).ToList();
        x.SubTotal = x.Lines.Sum(l => l.Amount);
        x.TaxTotal = x.Lines.Sum(l => l.TaxAmount);
        (x.GrandTotal, x.RoundOff) = Money.RoundToRupee(x.SubTotal + x.TaxTotal);
        x.AdvancePercent = req.AdvancePercent;
        x.AdvanceAmount = Money.RoundToRupee(x.GrandTotal * req.AdvancePercent / 100).GrandTotal;
    }

    private async Task<Validated> ValidateAsync(UpsertProformaInvoiceRequest req, CancellationToken ct)
    {
        if (req.Lines.Count == 0) throw new DomainException("Add at least one item.");
        if (req.Lines.GroupBy(l => l.CustomerPoLineId).Any(g => g.Count() > 1)) throw new DomainException("Each P.O. line can appear only once.");
        if (req.AdvancePercent is < 0 or > 100) throw new DomainException("The advance must be between 0 and 100 %.");
        var po = await db.CustomerPos.AsNoTracking().Include(p => p.Customer).Include(p => p.Lines).ThenInclude(l => l.Product)
            .FirstOrDefaultAsync(p => p.Id == req.CustomerPoId, ct) ?? throw new NotFoundException("Customer P.O. not found.");
        EnsureConfirmed(po);
        var date = req.ProformaDate ?? Today;
        if (date > Today) throw new DomainException("The date can't be in the future.");
        if (date < po.PoDate) throw new DomainException("The date can't be before the P.O. date.");
        if (req.ValidUntil is { } until && until < date) throw new DomainException("Valid until can't be before the proforma date.");
        var poLines = po.Lines.ToDictionary(l => l.Id);
        foreach (var l in req.Lines)
        {
            var pl = poLines.GetValueOrDefault(l.CustomerPoLineId) ?? throw new DomainException($"Every line must be a line of P.O. {po.Number}.");
            if (l.Quantity > pl.Quantity - pl.InvoicedQty)
                throw new DomainException($"Only {pl.Quantity - pl.InvoicedQty} left to invoice on P.O. line {pl.LineNo}.");
        }
        return new Validated(po, poLines);
    }
}
