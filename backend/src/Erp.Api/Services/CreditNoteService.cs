using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface ICreditNoteService
{
    Task<PagedResult<CreditNoteSummaryDto>> ListAsync(string? status, string? kind, Guid? customerId, Guid? salesInvoiceId, string? search,
        int page, int pageSize, CancellationToken ct);
    Task<CreditNoteDto> GetAsync(Guid id, CancellationToken ct);
    Task<CreditNoteDto> CreateAsync(UpsertCreditNoteRequest req, CancellationToken ct);
    Task<CreditNoteDto> UpdateAsync(Guid id, UpsertCreditNoteRequest req, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<CreditNoteDto> SubmitAsync(Guid id, CancellationToken ct);
    Task<CreditNoteDto> CancelAsync(Guid id, CancellationToken ct);
    /// <summary>Lines of the customer's issued invoices that still have quantity to return or amount to credit.</summary>
    Task<IReadOnlyList<CreditNoteSourceLineDto>> CreditableAsync(Guid customerId, Guid? salesInvoiceId, CancellationToken ct);
}

/// <summary>
/// Credit Note (ROADMAP.md Phase 2), the sales mirror of <see cref="DebitNoteService"/>. Sales Return: goods back from the
/// customer against issued invoice lines (quantity ≤ invoiced − returned, rate ≤ the invoice's, the invoice line's discount and
/// GST); submit posts them into the note's store at the invoice line's cost rate (<see cref="VoucherType.CreditNote"/>) and
/// raises <c>returned_qty</c>. Rate Difference: rate = difference per unit, the line's GST, no stock. Both raise
/// <c>credited_amount</c> (≤ the line's taxable amount). Submit and cancel lock the note, then its invoices in id order; an
/// invoice can't be cancelled while a draft or submitted credit note uses it.
/// </summary>
public sealed class CreditNoteService(ErpDbContext db, IStockPosting posting, ITenantContext tenant, TimeProvider clock) : ICreditNoteService
{
    private const string NumberPrefix = "CN";
    private DateOnly Today => clock.BusinessDate();

    public async Task<PagedResult<CreditNoteSummaryDto>> ListAsync(string? status, string? kind, Guid? customerId, Guid? salesInvoiceId,
        string? search, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.CreditNotes.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(d => d.Status == status);
        if (!string.IsNullOrWhiteSpace(kind)) q = q.Where(d => d.Kind == kind);
        if (customerId is not null) q = q.Where(d => d.CustomerId == customerId);
        if (salesInvoiceId is not null) q = q.Where(d => d.Lines.Any(l => l.SalesInvoiceId == salesInvoiceId));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = $"%{search.Trim()}%";
            q = q.Where(d => EF.Functions.ILike(d.Number, like) || EF.Functions.ILike(d.Customer!.Name, like) || EF.Functions.ILike(d.Reason, like));
        }
        var total = await q.LongCountAsync(ct);
        var items = await q.OrderByDescending(d => d.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(d => new CreditNoteSummaryDto(d.Id, d.Number, d.Kind, d.Status, d.NoteDate, d.Customer!.Name, d.Reason, d.Lines.Count,
                d.GrandTotal, d.CreatedAt))
            .ToListAsync(ct);
        return new PagedResult<CreditNoteSummaryDto>(items, page, pageSize, total);
    }

    public async Task<CreditNoteDto> GetAsync(Guid id, CancellationToken ct)
    {
        var d = await db.CreditNotes.AsNoTracking().Include(x => x.Customer).Include(x => x.Store)
            .Include(x => x.Lines.OrderBy(l => l.LineNo)).ThenInclude(l => l.Product!).ThenInclude(p => p.Uom)
            .AsSplitQuery().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Credit note not found.");
        var invoiceIds = d.Lines.Select(l => l.SalesInvoiceId).Distinct().ToList();
        var invoices = await db.SalesInvoices.AsNoTracking().Where(i => invoiceIds.Contains(i.Id))
            .Select(i => new { i.Id, i.Number, i.InvoiceType, i.BillingState, i.BillingCountry }).ToDictionaryAsync(i => i.Id, ct);
        var hsn = await db.SalesInvoiceLines.AsNoTracking().Where(l => invoiceIds.Contains(l.SalesInvoiceId))
            .ToDictionaryAsync(l => l.Id, l => l.HsnCode, ct);
        var companyState = await db.Organizations.AsNoTracking().Where(o => o.Id == tenant.OrganizationId).Select(o => o.State)
            .FirstOrDefaultAsync(ct);
        // GST follows the invoices credited, with the customer state and country frozen on them: an export invoice is always
        // inter-state (IGST), and a later edit of the customer doesn't change the tax of an issued note.
        var interState = invoices.Values.Any(i => i.InvoiceType == InvoiceType.Export
                                                  || SalesInvoiceService.IsInterState(companyState, i.BillingState, i.BillingCountry));
        var createdBy = await db.Users.AsNoTracking().Where(u => u.Id == d.CreatedByUserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        return new CreditNoteDto(d.Id, d.Number, d.Kind, d.Status, d.CustomerId, d.Customer!.Name, d.Customer.State, d.Customer.TaxId,
            d.NoteDate, d.StoreId, d.Store?.Name, d.Reason, d.Remarks, d.SubTotal, d.TaxTotal, d.RoundOff, d.GrandTotal, interState,
            AmountInWords.Rupees(d.GrandTotal), createdBy, d.CreatedAt, d.SubmittedAt, d.CancelledAt,
            d.Lines.OrderBy(l => l.LineNo).Select(l => new CreditNoteLineDto(l.Id, l.LineNo, l.SalesInvoiceLineId, l.SalesInvoiceId,
                invoices.GetValueOrDefault(l.SalesInvoiceId)?.Number ?? "", l.ProductId, l.Product!.Sku, l.Product.Name, l.Product.Uom?.Code,
                hsn.GetValueOrDefault(l.SalesInvoiceLineId), l.Quantity, l.Rate, l.DiscountPercent, l.TaxRate, l.Amount, l.TaxAmount)).ToList());
    }

    public async Task<IReadOnlyList<CreditNoteSourceLineDto>> CreditableAsync(Guid customerId, Guid? salesInvoiceId, CancellationToken ct) =>
        await (from l in db.SalesInvoiceLines.AsNoTracking()
               join i in db.SalesInvoices on l.SalesInvoiceId equals i.Id
               where i.CustomerId == customerId && i.Status == DocStatus.Submitted && l.Amount > l.CreditedAmount
                     && (salesInvoiceId == null || i.Id == salesInvoiceId)
               orderby i.InvoiceDate, i.Number, l.LineNo
               select new CreditNoteSourceLineDto(l.Id, i.Id, i.Number, i.InvoiceDate, l.ProductId, l.Product!.Sku, l.Product.Name,
                   l.Product.Uom!.Code, l.Quantity, l.Quantity - l.ReturnedQty, l.Rate, l.DiscountPercent, l.TaxRate, l.Amount - l.CreditedAmount))
            .Take(500).ToListAsync(ct);

    public async Task<CreditNoteDto> CreateAsync(UpsertCreditNoteRequest req, CancellationToken ct)
    {
        var sources = await ValidateAsync(req, ct);
        var date = req.NoteDate ?? Today;
        var id = await db.InTransactionAsync(async () =>
        {
            var storeId = await StoreAsync(req, ct);
            var d = new CreditNote
            {
                Id = Guid.NewGuid(), Number = await posting.NextFyNumberAsync(NumberPrefix, date, ct),
                CreatedByUserId = tenant.UserId, Status = DocStatus.Draft,
            };
            Apply(d, req, storeId, sources);
            db.CreditNotes.Add(d);
            await db.SaveChangesAsync(ct);
            return d.Id;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<CreditNoteDto> UpdateAsync(Guid id, UpsertCreditNoteRequest req, CancellationToken ct)
    {
        var sources = await ValidateAsync(req, ct);
        await db.InTransactionAsync(async () =>
        {
            var d = await db.LockAsync<CreditNote>("credit_notes", id, "Credit note not found.", ct);
            if (d.Status != DocStatus.Draft) throw new DomainException($"A {d.Status.ToLowerInvariant()} credit note can't be edited.");
            if (d.Kind != req.Kind) throw new DomainException("The kind of a credit note can't change; delete the draft and raise a new one.");
            if (FinancialYear.StartYear(req.NoteDate ?? Today) != FinancialYear.StartYear(d.NoteDate))
                throw new DomainException($"The date must stay in financial year {FinancialYear.Label(d.NoteDate)} (the number's year).");
            var storeId = await StoreAsync(req, ct);
            await db.CreditNoteLines.Where(l => l.CreditNoteId == id).ExecuteDeleteAsync(ct);
            Apply(d, req, storeId, sources);
            foreach (var line in d.Lines) { line.CreditNoteId = id; db.CreditNoteLines.Add(line); }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct) =>
        await db.InTransactionAsync(async () =>
        {
            var d = await db.LockAsync<CreditNote>("credit_notes", id, "Credit note not found.", ct);
            if (d.Status != DocStatus.Draft) throw new DomainException("Only drafts can be deleted; cancel a submitted credit note instead.");
            db.CreditNotes.Remove(d);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    public async Task<CreditNoteDto> SubmitAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var d = await db.LockAsync<CreditNote>("credit_notes", id, "Credit note not found.", ct);
            if (d.Status != DocStatus.Draft) throw new DomainException($"This credit note is already {d.Status.ToLowerInvariant()}.");
            var lines = await db.CreditNoteLines.Where(l => l.CreditNoteId == id).OrderBy(l => l.LineNo).ToListAsync(ct);
            var invoiceLines = await LockInvoicesAsync(lines, checkState: true, ct);
            foreach (var l in lines)
            {
                var il = invoiceLines[l.SalesInvoiceLineId];
                if (d.Kind == CreditNoteKind.SalesReturn)
                {
                    var left = il.Quantity - il.ReturnedQty;
                    if (l.Quantity > left)
                        throw new DomainException($"Only {Math.Max(0, left)} more of {il.Product!.Sku} can be returned " +
                                                  $"({il.ReturnedQty} of {il.Quantity} invoiced already returned).");
                    il.ReturnedQty += l.Quantity;
                    l.CostRate = il.CostRate;
                }
                var creditable = il.Amount - il.CreditedAmount;
                if (l.Amount > creditable)
                    throw new DomainException($"Only {creditable:0.00} more of {il.Product!.Sku}'s invoiced amount can be credited " +
                                              $"({il.CreditedAmount:0.00} of {il.Amount:0.00} already credited).");
                il.CreditedAmount += l.Amount;
            }
            // Under the invoice locks, which receipts take too: the note can't credit money that was already received.
            await db.EnsureNoteFitsAsync(SettlementKind.SalesInvoice,
                lines.Select(l => (l.SalesInvoiceId, l.Amount + l.TaxAmount + (l.LineNo == 1 ? d.RoundOff : 0m))), ct);
            if (d.Kind == CreditNoteKind.SalesReturn)
            {
                await posting.EnsureDefaultStoreAsync(ct);
                await posting.PostAsync(lines.Select(l => new StockMovement(l.ProductId, d.StoreId!.Value, l.Quantity, l.CostRate)).ToList(),
                    new Voucher(VoucherType.CreditNote, d.Id, d.Number, d.NoteDate), ct);
            }
            d.Status = DocStatus.Submitted;
            d.SubmittedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<CreditNoteDto> CancelAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var d = await db.LockAsync<CreditNote>("credit_notes", id, "Credit note not found.", ct);
            if (d.Status != DocStatus.Submitted) throw new DomainException("Only submitted credit notes can be cancelled.");
            var lines = await db.CreditNoteLines.AsNoTracking().Where(l => l.CreditNoteId == id).ToListAsync(ct);
            var invoiceLines = await LockInvoicesAsync(lines, checkState: false, ct);
            foreach (var l in lines)
            {
                var il = invoiceLines[l.SalesInvoiceLineId];
                il.CreditedAmount = Math.Max(0, il.CreditedAmount - l.Amount);
                if (d.Kind == CreditNoteKind.SalesReturn) il.ReturnedQty = Math.Max(0, il.ReturnedQty - l.Quantity);
            }
            if (d.Kind == CreditNoteKind.SalesReturn)
            {
                // Take the returned goods out again (refused if they have since been used: the store would go negative).
                var rows = await db.StockLedger.AsNoTracking()
                    .Where(r => r.VoucherType == VoucherType.CreditNote && r.VoucherId == d.Id && !r.IsReversal).ToListAsync(ct);
                await posting.PostAsync(rows.Select(r => new StockMovement(r.ProductId, r.StoreId, -r.QtyChange, r.Rate)).ToList(),
                    new Voucher(VoucherType.CreditNote, d.Id, d.Number, Today, IsReversal: true), ct);
            }
            d.Status = DocStatus.Cancelled;
            d.CancelledAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    /// <summary>Locks the note's invoices in id order and loads their lines, tracked.</summary>
    private async Task<Dictionary<Guid, SalesInvoiceLine>> LockInvoicesAsync(IEnumerable<CreditNoteLine> lines, bool checkState, CancellationToken ct)
    {
        var ids = lines.Select(l => l.SalesInvoiceId).Distinct().OrderBy(x => x).ToList();
        foreach (var iid in ids)
        {
            var i = await db.LockAsync<SalesInvoice>("sales_invoices", iid, "Invoice not found.", ct);
            if (checkState && i.Status != DocStatus.Submitted) throw new DomainException($"Invoice {i.Number} is {i.Status.ToLowerInvariant()}.");
        }
        return await db.SalesInvoiceLines.Include(l => l.Product).Where(l => ids.Contains(l.SalesInvoiceId)).ToDictionaryAsync(l => l.Id, ct);
    }

    private async Task<Guid?> StoreAsync(UpsertCreditNoteRequest req, CancellationToken ct)
    {
        if (req.Kind != CreditNoteKind.SalesReturn) return null;
        if (req.StoreId is { } sid)
        {
            if (!await db.Stores.AnyAsync(s => s.Id == sid && s.IsActive, ct)) throw new DomainException("Choose an active store for the returned goods.");
            return sid;
        }
        return await posting.EnsureDefaultStoreAsync(ct);
    }

    private sealed record Source(SalesInvoiceLine Line);

    private void Apply(CreditNote d, UpsertCreditNoteRequest req, Guid? storeId, Dictionary<Guid, Source> sources)
    {
        d.Kind = req.Kind;
        d.CustomerId = req.CustomerId;
        d.NoteDate = req.NoteDate ?? Today;
        d.StoreId = storeId;
        d.Reason = req.Reason.Trim();
        d.Remarks = string.IsNullOrWhiteSpace(req.Remarks) ? null : req.Remarks.Trim();
        d.Lines = req.Lines.Select((l, i) =>
        {
            var il = sources[l.SalesInvoiceLineId].Line;
            var discount = req.Kind == CreditNoteKind.SalesReturn ? il.DiscountPercent : 0;
            var (_, _, amount, tax) = Money.Line(l.Quantity, l.Rate, discount, il.TaxRate);
            return new CreditNoteLine
            {
                LineNo = i + 1, SalesInvoiceLineId = il.Id, SalesInvoiceId = il.SalesInvoiceId, ProductId = il.ProductId,
                Quantity = l.Quantity, Rate = l.Rate, DiscountPercent = discount, TaxRate = il.TaxRate, Amount = amount, TaxAmount = tax,
                CostRate = il.CostRate,
            };
        }).ToList();
        var t = PurchaseOrderService.Totals(d.Lines.Select(l => (l.Amount, l.TaxAmount, l.TaxRate)).ToList(), 0, 0, 0, 0);
        d.SubTotal = t.SubTotal;
        d.TaxTotal = t.TaxTotal;
        (d.GrandTotal, d.RoundOff) = (t.GrandTotal, t.RoundOff);
    }

    /// <summary>Checks the request against the invoices as they are now (submit checks again under the locks).</summary>
    private async Task<Dictionary<Guid, Source>> ValidateAsync(UpsertCreditNoteRequest req, CancellationToken ct)
    {
        if (!CreditNoteKind.All.Contains(req.Kind)) throw new DomainException("Kind must be Sales Return or Rate Difference.");
        if (req.Lines.Count == 0) throw new DomainException("Add at least one line.");
        if (req.Lines.GroupBy(l => l.SalesInvoiceLineId).Any(g => g.Count() > 1)) throw new DomainException("Each invoice line can appear only once.");
        if (string.IsNullOrWhiteSpace(req.Reason)) throw new DomainException("Give the reason for the credit note.");
        if (!await db.Customers.AnyAsync(c => c.Id == req.CustomerId, ct)) throw new NotFoundException("Customer not found.");
        var date = req.NoteDate ?? Today;
        if (date > Today) throw new DomainException("The date can't be in the future.");

        var ids = req.Lines.Select(l => l.SalesInvoiceLineId).ToList();
        var lines = await db.SalesInvoiceLines.AsNoTracking().Include(l => l.Product).Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
        if (lines.Count != ids.Count) throw new DomainException("A line isn't an invoice line of this customer.");
        var invoiceIds = lines.Values.Select(l => l.SalesInvoiceId).Distinct().ToList();
        var invoices = await db.SalesInvoices.AsNoTracking().Where(i => invoiceIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        foreach (var i in invoices.Values)
        {
            if (i.CustomerId != req.CustomerId) throw new DomainException($"Invoice {i.Number} is for another customer.");
            if (i.Status != DocStatus.Submitted) throw new DomainException($"Invoice {i.Number} is {i.Status.ToLowerInvariant()}: only issued invoices can be credited.");
            if (date < i.InvoiceDate) throw new DomainException($"The date can't be before invoice {i.Number}'s date.");
        }
        var sources = new Dictionary<Guid, Source>();
        foreach (var l in req.Lines)
        {
            var il = lines[l.SalesInvoiceLineId];
            var number = invoices[il.SalesInvoiceId].Number;
            if (req.Kind == CreditNoteKind.SalesReturn)
            {
                if (l.Quantity > il.Quantity - il.ReturnedQty)
                    throw new DomainException($"Only {Math.Max(0, il.Quantity - il.ReturnedQty)} of {il.Product!.Sku} on invoice {number} " +
                                              "are invoiced and not yet returned.");
                if (l.Rate > il.Rate) throw new DomainException($"{il.Product!.Sku}: the rate can't be more than the invoiced {il.Rate:0.00}.");
            }
            else
            {
                if (l.Quantity > il.Quantity) throw new DomainException($"{il.Product!.Sku}: only {il.Quantity} were invoiced on {number}.");
                if (l.Rate > il.Rate) throw new DomainException($"{il.Product!.Sku}: the difference can't be more than the invoiced rate {il.Rate:0.00}.");
            }
            var discount = req.Kind == CreditNoteKind.SalesReturn ? il.DiscountPercent : 0;
            var (_, _, amount, _) = Money.Line(l.Quantity, l.Rate, discount, il.TaxRate);
            if (amount > il.Amount - il.CreditedAmount)
                throw new DomainException($"{il.Product!.Sku}: only {il.Amount - il.CreditedAmount:0.00} of invoice {number}'s amount is left to credit.");
            sources[il.Id] = new Source(il);
        }
        return sources;
    }
}
