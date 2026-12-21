using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface ISalesInvoiceService
{
    /// <param name="invoiceType">Domestic or Export (null = both).</param>
    Task<PagedResult<SalesInvoiceSummaryDto>> ListAsync(string? status, Guid? customerId, Guid? customerPoId, string? search,
        int page, int pageSize, CancellationToken ct, string? invoiceType = null);
    Task<SalesInvoiceDto> GetAsync(Guid id, CancellationToken ct);
    /// <param name="format">null = the usual format, "built-in", or a print template id (the print screen's picker).</param>
    Task<InvoicePrintDto> PrintAsync(Guid id, string? format, CancellationToken ct);
    Task<SalesInvoiceDto> CreateAsync(UpsertSalesInvoiceRequest req, CancellationToken ct);
    Task<SalesInvoiceDto> UpdateAsync(Guid id, UpsertSalesInvoiceRequest req, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<SalesInvoiceDto> SubmitAsync(Guid id, CancellationToken ct);
    Task<SalesInvoiceDto> CancelAsync(Guid id, CancellationToken ct);
}

/// <summary>
/// Sales invoice: Draft → Submitted (the items leave the store at the moving-average rate and the P.O. lines'
/// invoiced quantity goes up; the P.O. completes when everything is invoiced) → Cancelled (reversed).
/// An invoice made from a delivery challan moves no stock (the challan did) and bills the challan's lines; its quantities
/// change under the P.O. lock only (the challan row is never locked here, so challan → P.O. stays the only lock order).
/// A direct P.O. invoice dispatches as it invoices: it raises dispatched_qty too.
/// An export invoice is the same document with a currency: line rates are entered in that currency and converted to rupees at
/// the invoice's exchange rate (every stored amount stays in rupees); under LUT it carries no GST, otherwise IGST.
/// </summary>
public sealed class SalesInvoiceService(ErpDbContext db, IStockPosting posting, ITenantContext tenant, TimeProvider clock,
    IPrintTemplateService templates) : ISalesInvoiceService
{
    private DateOnly Today => clock.BusinessDate();

    public async Task<PagedResult<SalesInvoiceSummaryDto>> ListAsync(string? status, Guid? customerId, Guid? customerPoId, string? search,
        int page, int pageSize, CancellationToken ct, string? invoiceType = null)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.SalesInvoices.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(i => i.Status == status);
        if (customerId is not null) q = q.Where(i => i.CustomerId == customerId);
        if (customerPoId is not null) q = q.Where(i => i.CustomerPoId == customerPoId);
        if (!string.IsNullOrWhiteSpace(invoiceType)) q = q.Where(i => i.InvoiceType == invoiceType);
        if (!string.IsNullOrWhiteSpace(search))
            q = q.Where(i => EF.Functions.ILike(i.Number, $"%{search}%") || EF.Functions.ILike(i.BillingName, $"%{search}%")
                             || EF.Functions.ILike(i.CustomerPo!.Number, $"%{search}%"));
        var total = await q.LongCountAsync(ct);
        var items = await q.OrderByDescending(i => i.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(i => new SalesInvoiceSummaryDto(i.Id, i.Number, i.Status, i.InvoiceDate, i.DueDate, i.Customer!.Name,
                i.CustomerPo!.Number, i.Lines.Count, i.GrandTotal, i.CreatedAt, i.InvoiceType, i.CurrencyCode))
            .ToListAsync(ct);
        return new PagedResult<SalesInvoiceSummaryDto>(items, page, pageSize, total);
    }

    public async Task<SalesInvoiceDto> GetAsync(Guid id, CancellationToken ct)
    {
        var company = await CompanyAsync(ct);
        var dto = ToDto(await LoadAsync(id, ct), company.State);
        // Credit notes raised on it (Detail = kind · reason).
        var notes = await db.CreditNotes.AsNoTracking().Where(c => c.Lines.Any(l => l.SalesInvoiceId == id)).OrderBy(c => c.CreatedAt)
            .Select(c => new DocumentLinkDto(c.Id, c.Number, c.Status, c.NoteDate, c.GrandTotal, c.Kind + " · " + c.Reason)).ToListAsync(ct);
        return dto with { CreditNotes = notes };
    }

    /// <summary>
    /// Issued and cancelled invoices print with the template version frozen when they were issued (none = built-in);
    /// drafts with the organization's current default. The print screen may pick any other current format of the page
    /// (<paramref name="format"/>). A template that fails to render falls back to the built-in layout.
    /// </summary>
    public async Task<InvoicePrintDto> PrintAsync(Guid id, string? format, CancellationToken ct)
    {
        var company = await CompanyAsync(ct);
        var entity = await LoadAsync(id, ct);
        var dto = ToDto(entity, company.State);
        var (irn, ewb) = await GstDocumentService.LatestAsync(db, id, ct);
        var issued = entity.Status != DocStatus.Draft;
        var choice = await templates.ChooseAsync(PageKeys.SalesInvoices, format, issued, issued ? entity.PrintTemplateId : null, ct);
        if (choice.Template is not { } template) return new InvoicePrintDto(company, dto, null, null, choice.Formats, irn, ewb);
        try
        {
            var r = PrintTemplateRenderer.Render(template.Body, PrintTemplateRenderer.InvoiceModel(company, dto));
            return new InvoicePrintDto(company, dto, new RenderedTemplateDto(template.Id, template.Name, template.Version, r.Html, r.Css),
                null, choice.Formats, irn, ewb);
        }
        catch (DomainException e)
        {
            return new InvoicePrintDto(company, dto, null,
                $"Template \"{template.Name}\" (version {template.Version}) could not be used: {e.Message} Printed with the built-in layout.",
                choice.Formats, irn, ewb);
        }
    }

    public async Task<SalesInvoiceDto> CreateAsync(UpsertSalesInvoiceRequest req, CancellationToken ct)
    {
        await posting.EnsureDefaultStoreAsync(ct);
        var v = await ValidateAsync(req, ct);
        var id = await db.InTransactionAsync(async () =>
        {
            var inv = new SalesInvoice
            {
                Id = Guid.NewGuid(), Number = await posting.NextNumberAsync("SI", ct),
                CreatedByUserId = tenant.UserId, Status = DocStatus.Draft,
            };
            Apply(inv, req, v);
            db.SalesInvoices.Add(inv);
            await db.SaveChangesAsync(ct);
            return inv.Id;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<SalesInvoiceDto> UpdateAsync(Guid id, UpsertSalesInvoiceRequest req, CancellationToken ct)
    {
        var v = await ValidateAsync(req, ct);
        await db.InTransactionAsync(async () =>
        {
            // Locked, so it can't be submitted between the check and the save (submitting locks the row too).
            var inv = await db.LockAsync<SalesInvoice>("sales_invoices", id, "Invoice not found.", ct);
            if (inv.Status != DocStatus.Draft) throw new DomainException($"A {inv.Status.ToLowerInvariant()} invoice can't be edited.");
            await db.Entry(inv).Collection(x => x.Lines).LoadAsync(ct);
            db.SalesInvoiceLines.RemoveRange(inv.Lines);
            inv.Lines = [];
            Apply(inv, req, v);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct) =>
        await db.InTransactionAsync(async () =>
        {
            var inv = await db.LockAsync<SalesInvoice>("sales_invoices", id, "Invoice not found.", ct);
            if (inv.Status != DocStatus.Draft) throw new DomainException("Only drafts can be deleted; cancel a submitted invoice instead.");
            db.SalesInvoices.Remove(inv);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    public async Task<SalesInvoiceDto> SubmitAsync(Guid id, CancellationToken ct)
    {
        await posting.EnsureDefaultStoreAsync(ct);
        await db.InTransactionAsync(async () =>
        {
            var inv = await db.LockAsync<SalesInvoice>("sales_invoices", id, "Invoice not found.", ct);
            if (inv.Status != DocStatus.Draft) throw new DomainException($"This invoice is already {inv.Status.ToLowerInvariant()}.");
            await db.Entry(inv).Collection(x => x.Lines).LoadAsync(ct);
            var store = await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == inv.StoreId, ct) ?? throw new NotFoundException("Store not found.");
            if (!store.IsActive) throw new DomainException($"Store {store.Name} is inactive.");

            // Customer details are copied again now, so the printed invoice shows what was true when it was issued.
            var customer = await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == inv.CustomerId, ct)
                           ?? throw new NotFoundException("Customer not found.");
            Snapshot(inv, customer);

            var lines = inv.Lines.OrderBy(l => l.LineNo).ToList();
            if (inv.CustomerPoId is { } poId)
            {
                var po = await db.LockAsync<CustomerPo>("customer_pos", poId, "Customer P.O. not found.", ct);
                if (po.Status != CustomerPoStatus.Confirmed)
                    throw new DomainException($"P.O. {po.Number} is {po.Status.ToLowerInvariant()}; only confirmed P.O.s can be invoiced.");
                CustomerPoRules.EnsureReleased(po);
                var poLines = await db.CustomerPoLines.Where(l => l.CustomerPoId == poId).ToListAsync(ct);
                if (inv.DeliveryChallanId is { } dcId)
                {
                    // Challan cancel locks the P.O. before checking invoiced_qty, so reading its status here is safe.
                    var dc = await db.DeliveryChallans.FirstOrDefaultAsync(d => d.Id == dcId, ct) ?? throw new NotFoundException("Delivery challan not found.");
                    if (dc.Status != DocStatus.Submitted)
                        throw new DomainException($"Delivery challan {dc.Number} is {dc.Status.ToLowerInvariant()}; only submitted challans can be invoiced.");
                    var dcLines = await db.DeliveryChallanLines.Where(l => l.DeliveryChallanId == dcId).ToListAsync(ct);
                    foreach (var l in lines)
                    {
                        var dl = dcLines.Single(x => x.Id == l.DeliveryChallanLineId);
                        var left = dl.Quantity - dl.InvoicedQty;
                        if (l.Quantity > left)
                            throw new DomainException($"Line {l.LineNo}: only {left} left to invoice on challan {dc.Number} ({dl.InvoicedQty} of {dl.Quantity} invoiced).");
                        dl.InvoicedQty += l.Quantity;
                        poLines.Single(x => x.Id == l.CustomerPoLineId).InvoicedQty += l.Quantity;
                        l.CostRate = dl.CostRate;
                    }
                }
                else
                {
                    foreach (var l in lines)
                    {
                        var pl = poLines.Single(x => x.Id == l.CustomerPoLineId);
                        var left = pl.Quantity - pl.DispatchedQty;
                        if (l.Quantity > left)
                            throw new DomainException($"Line {l.LineNo}: only {left} left to invoice on P.O. {po.Number} ({pl.DispatchedQty} of {pl.Quantity} dispatched or invoiced).");
                        pl.DispatchedQty += l.Quantity;
                        pl.InvoicedQty += l.Quantity;
                    }
                }
                if (poLines.All(pl => pl.InvoicedQty >= pl.Quantity))
                {
                    po.Status = CustomerPoStatus.Completed;
                    po.CompletedAt = clock.GetUtcNow().UtcDateTime;
                }
            }

            if (inv.DeliveryChallanId is null)
            {
                var posted = await posting.PostAsync(lines.Select(l => new StockMovement(l.ProductId, inv.StoreId, -l.Quantity)).ToList(),
                    new Voucher(VoucherType.SalesInvoice, inv.Id, inv.Number, inv.InvoiceDate), ct);
                for (var i = 0; i < lines.Count; i++) lines[i].CostRate = posted[i].Rate;
                inv.CostOfGoods = posted.Sum(p => Math.Abs(p.ValueChange));
            }
            else inv.CostOfGoods = Money.R2(lines.Sum(l => l.Quantity * l.CostRate));
            // Freeze the print layout: later template edits never change how an issued invoice reprints.
            inv.PrintTemplateId = (await templates.DefaultAsync(PageKeys.SalesInvoices, ct))?.Id;
            inv.Status = DocStatus.Submitted;
            inv.SubmittedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<SalesInvoiceDto> CancelAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var inv = await db.LockAsync<SalesInvoice>("sales_invoices", id, "Invoice not found.", ct);
            if (inv.Status != DocStatus.Submitted) throw new DomainException("Only submitted invoices can be cancelled.");
            await db.EnsureNotSettledAsync(SettlementKind.SalesInvoice, id, ct);
            var credit = await db.CreditNotes.AsNoTracking()
                .Where(c => c.Status != DocStatus.Cancelled && c.Lines.Any(l => l.SalesInvoiceId == id)).Select(c => c.Number).FirstOrDefaultAsync(ct);
            if (credit is not null) throw new DomainException($"Credit note {credit} is raised on this invoice: cancel or delete it first.");
            var gst = await db.GstDocuments.AsNoTracking()
                .Where(d => d.SalesInvoiceId == id && GstDocumentStatus.Live.Contains(d.Status)).Select(d => d.Kind).ToListAsync(ct);
            if (gst.Count > 0)
                throw new DomainException($"Cancel the {string.Join(" and the ", gst.OrderDescending().Select(k => k.ToLowerInvariant()))} first (within 24 hours); after that, raise a credit note.");
            await db.Entry(inv).Collection(x => x.Lines).LoadAsync(ct);

            if (inv.CustomerPoId is { } poId)
            {
                var po = await db.LockAsync<CustomerPo>("customer_pos", poId, "Customer P.O. not found.", ct);
                var poLines = await db.CustomerPoLines.Where(l => l.CustomerPoId == poId).ToListAsync(ct);
                var dcLines = inv.DeliveryChallanId is { } dcId
                    ? await db.DeliveryChallanLines.Where(l => l.DeliveryChallanId == dcId).ToDictionaryAsync(l => l.Id, ct)
                    : null;
                foreach (var l in inv.Lines)
                {
                    var pl = poLines.Single(x => x.Id == l.CustomerPoLineId);
                    pl.InvoicedQty = Math.Max(0, pl.InvoicedQty - l.Quantity);
                    if (dcLines is not null)
                    {
                        var dl = dcLines[l.DeliveryChallanLineId!.Value];
                        dl.InvoicedQty = Math.Max(0, dl.InvoicedQty - l.Quantity);
                    }
                    else pl.DispatchedQty = Math.Max(pl.InvoicedQty, pl.DispatchedQty - l.Quantity);
                }
                if (po.Status == CustomerPoStatus.Completed)
                {
                    po.Status = CustomerPoStatus.Confirmed;
                    po.CompletedAt = null;
                }
            }

            var rows = await db.StockLedger.AsNoTracking()
                .Where(l => l.VoucherId == inv.Id && l.VoucherType == VoucherType.SalesInvoice && !l.IsReversal)
                .OrderByDescending(l => l.Id).ToListAsync(ct);
            if (rows.Count > 0)   // none for an invoice made from a delivery challan
                await posting.PostAsync(rows.Select(r => new StockMovement(r.ProductId, r.StoreId, -r.QtyChange, r.Rate)).ToList(),
                    new Voucher(VoucherType.SalesInvoice, inv.Id, inv.Number, Today, IsReversal: true), ct);

            inv.Status = DocStatus.Cancelled;
            inv.CancelledAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    // ------------------------------------------------------------------ helpers

    private sealed record Validated(Customer Customer, CustomerPo? Po, DeliveryChallan? Dc, Guid StoreId,
        IReadOnlyList<(SalesInvoiceLineRequest Req, Product Product, CustomerPoLine? PoLine, DeliveryChallanLine? DcLine)> Lines,
        Export? Export);

    /// <summary>An export invoice's currency, the exchange rate used and the GST mode.</summary>
    private sealed record Export(string CurrencyCode, decimal ExchangeRate, string TaxMode);

    private async Task<Export?> ValidateExportAsync(UpsertSalesInvoiceRequest req, DateOnly date, CancellationToken ct)
    {
        if (req.Export is not { } x) return null;
        if (!ExportTaxMode.All.Contains(x.TaxMode)) throw new DomainException("GST on the export is LUT (zero-rated) or IGST.");
        var code = x.CurrencyCode.Trim().ToUpperInvariant();
        var currency = await db.Currencies.AsNoTracking().FirstOrDefaultAsync(c => c.Code == code, ct)
                       ?? throw new DomainException($"Add {code} in Master › General › Currencies first.");
        if (!currency.IsActive) throw new DomainException($"Currency {code} is inactive.");
        var rate = x.ExchangeRate ?? await db.CurrencyRates.AsNoTracking()
            .Where(r => r.CurrencyId == currency.Id && r.RateDate <= date).OrderByDescending(r => r.RateDate)
            .Select(r => (decimal?)r.Rate).FirstOrDefaultAsync(ct)
            ?? throw new DomainException($"No {code} rate on or before {date:dd MMM yyyy}: enter one in Master › General › Currencies or on the invoice.");
        if (rate <= 0) throw new DomainException("The exchange rate must be more than zero.");
        if (req.Lines.Any(l => l.ForeignRate is null)) throw new DomainException($"Enter every line's rate in {code}.");
        return new Export(code, Math.Round(rate, 4, MidpointRounding.AwayFromZero), x.TaxMode);
    }

    private async Task<Validated> ValidateAsync(UpsertSalesInvoiceRequest req, CancellationToken ct)
    {
        var date = req.InvoiceDate ?? Today;
        if (date > Today) throw new DomainException("Invoice date can't be in the future.");
        if (req.DueDate is { } due && due < date) throw new DomainException("Due date can't be before the invoice date.");
        if (req.Lines.Count == 0) throw new DomainException("Add at least one item.");

        CustomerPo? po = null;
        DeliveryChallan? dc = null;
        Dictionary<Guid, CustomerPoLine> poLines = [];
        Guid customerId;
        var storeId = req.StoreId;
        if (req.DeliveryChallanId is { } dcId)
        {
            dc = await db.DeliveryChallans.AsNoTracking().Include(d => d.Lines).Include(d => d.CustomerPo)
                .FirstOrDefaultAsync(d => d.Id == dcId, ct) ?? throw new NotFoundException("Delivery challan not found.");
            if (dc.Status != DocStatus.Submitted)
                throw new DomainException($"Delivery challan {dc.Number} is {dc.Status.ToLowerInvariant()}; only submitted challans can be invoiced.");
            if (req.CustomerPoId is { } other && other != dc.CustomerPoId) throw new DomainException("The P.O. must be the challan's P.O.");
            po = dc.CustomerPo!;
            if (po.Status != CustomerPoStatus.Confirmed)
                throw new DomainException($"P.O. {po.Number} is {po.Status.ToLowerInvariant()}; only confirmed P.O.s can be invoiced.");
            CustomerPoRules.EnsureReleased(po);
            if (req.CustomerId is { } c && c != po.CustomerId) throw new DomainException("The customer must be the P.O.'s customer.");
            customerId = po.CustomerId;
            storeId = dc.StoreId;
            poLines = await db.CustomerPoLines.AsNoTracking().Where(l => l.CustomerPoId == po.Id).ToDictionaryAsync(l => l.Id, ct);
        }
        else if (req.CustomerPoId is { } poId)
        {
            po = await db.CustomerPos.AsNoTracking().FirstOrDefaultAsync(p => p.Id == poId, ct) ?? throw new NotFoundException("Customer P.O. not found.");
            if (po.Status != CustomerPoStatus.Confirmed)
                throw new DomainException($"P.O. {po.Number} is {po.Status.ToLowerInvariant()}; only confirmed P.O.s can be invoiced.");
            CustomerPoRules.EnsureReleased(po);
            if (req.CustomerId is { } c && c != po.CustomerId) throw new DomainException("The customer must be the P.O.'s customer.");
            customerId = po.CustomerId;
            poLines = await db.CustomerPoLines.AsNoTracking().Where(l => l.CustomerPoId == poId).ToDictionaryAsync(l => l.Id, ct);
        }
        else customerId = req.CustomerId ?? throw new DomainException("Choose a customer or a P.O.");

        var customer = await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == customerId, ct)
                       ?? throw new NotFoundException("Customer not found.");

        var resolved = new List<(SalesInvoiceLineRequest, Guid ProductId, CustomerPoLine?, DeliveryChallanLine?)>();
        foreach (var l in req.Lines)
        {
            if (dc is not null)
            {
                var dl = dc.Lines.FirstOrDefault(x => x.Id == l.DeliveryChallanLineId)
                         ?? throw new DomainException($"Every line must be a line of delivery challan {dc.Number}.");
                if (l.CustomerPoLineId is { } lid && lid != dl.CustomerPoLineId) throw new DomainException("A line's P.O. line must be the challan line's.");
                if (l.ProductId is { } p && p != dl.ProductId) throw new DomainException("A line's item must be the challan line's item.");
                if (l.Quantity > dl.Quantity - dl.InvoicedQty)
                    throw new DomainException($"Only {dl.Quantity - dl.InvoicedQty} left to invoice on challan line {dl.LineNo}.");
                resolved.Add((l, dl.ProductId, poLines[dl.CustomerPoLineId], dl));
            }
            else if (po is not null)
            {
                if (l.DeliveryChallanLineId is not null) throw new DomainException("Choose the delivery challan to invoice its lines.");
                if (l.CustomerPoLineId is not { } lid || !poLines.TryGetValue(lid, out var pl))
                    throw new DomainException($"Every line must be a line of P.O. {po.Number}.");
                if (l.ProductId is { } p && p != pl.ProductId) throw new DomainException("A line's item must be the P.O. line's item.");
                if (l.Quantity > pl.Quantity - pl.DispatchedQty)
                    throw new DomainException($"Only {pl.Quantity - pl.DispatchedQty} left to invoice on P.O. line {pl.LineNo} (the rest is dispatched on delivery challans or invoiced).");
                resolved.Add((l, pl.ProductId, pl, null));
            }
            else
            {
                if (l.CustomerPoLineId is not null || l.DeliveryChallanLineId is not null)
                    throw new DomainException("Choose the P.O. to invoice its lines.");
                resolved.Add((l, l.ProductId ?? throw new DomainException("Choose an item for every line."), null, null));
            }
        }
        if (resolved.GroupBy(r => r.ProductId).Any(g => g.Count() > 1)) throw new DomainException("Each item can appear only once.");

        var ids = resolved.Select(r => r.ProductId).ToList();
        var products = await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        if (products.Count != ids.Count) throw new NotFoundException("One or more items not found.");
        if (products.Values.FirstOrDefault(p => !p.IsActive) is { } inactive) throw new DomainException($"Item {inactive.Sku} is inactive.");

        if (dc is null)   // a challan's goods have already left its store
        {
            var store = await db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == storeId, ct) ?? throw new NotFoundException("Store not found.");
            if (!store.IsActive) throw new DomainException($"Store {store.Name} is inactive.");
        }

        var export = await ValidateExportAsync(req, date, ct);
        return new Validated(customer, po, dc, storeId, resolved.Select(r => (r.Item1, products[r.ProductId], r.Item3, r.Item4)).ToList(), export);
    }

    private void Apply(SalesInvoice inv, UpsertSalesInvoiceRequest req, Validated v)
    {
        inv.CustomerId = v.Customer.Id;
        inv.CustomerPoId = v.Po?.Id;
        inv.DeliveryChallanId = v.Dc?.Id;
        inv.InvoiceDate = req.InvoiceDate ?? Today;
        inv.DueDate = req.DueDate ?? inv.InvoiceDate.AddDays(v.Customer.PaymentTermsDays);
        inv.StoreId = v.StoreId;
        inv.ShippingAddress = string.IsNullOrWhiteSpace(req.ShippingAddress) ? v.Dc?.ShippingAddress : req.ShippingAddress.Trim();
        inv.Remarks = string.IsNullOrWhiteSpace(req.Remarks) ? null : req.Remarks.Trim();
        Snapshot(inv, v.Customer);
        var ex = v.Export;
        string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        inv.InvoiceType = ex is null ? InvoiceType.Domestic : InvoiceType.Export;
        inv.CurrencyCode = ex?.CurrencyCode;
        inv.ExchangeRate = ex?.ExchangeRate;
        inv.ExportTaxMode = ex?.TaxMode;
        inv.PortOfLoading = ex is null ? null : Clean(req.Export!.PortOfLoading);
        inv.PortOfDischarge = ex is null ? null : Clean(req.Export!.PortOfDischarge);
        inv.DestinationCountry = ex is null ? null : Clean(req.Export!.DestinationCountry);
        inv.ShippingBillNo = ex is null ? null : Clean(req.Export!.ShippingBillNo);
        inv.ShippingBillDate = ex is null ? null : req.Export!.ShippingBillDate;

        decimal gross = 0, discount = 0;
        inv.Lines = v.Lines.Select((x, i) =>
        {
            // Export: the rupee rate comes from the foreign rate; under LUT the supply is zero-rated.
            var taxRate = ex?.TaxMode == ExportTaxMode.Lut ? 0 : x.Req.TaxRate ?? x.PoLine?.TaxRate ?? x.Product.TaxRate;
            // From the foreign rate as it is stored (4 decimals).
            var foreign = ex is null ? (decimal?)null : Math.Round(x.Req.ForeignRate!.Value, 4, MidpointRounding.AwayFromZero);
            var rate = ex is null ? x.Req.Rate : Money.R2(foreign!.Value * ex.ExchangeRate);
            var m = Money.Line(x.Req.Quantity, rate, x.Req.DiscountPercent, taxRate);
            gross += m.Gross;
            discount += m.Discount;
            return new SalesInvoiceLine
            {
                LineNo = i + 1, ProductId = x.Product.Id, CustomerPoLineId = x.PoLine?.Id, DeliveryChallanLineId = x.DcLine?.Id,
                HsnCode = x.Product.HsnCode, Quantity = x.Req.Quantity, Rate = rate, DiscountPercent = x.Req.DiscountPercent,
                ForeignRate = foreign,
                Amount = m.Amount, TaxRate = taxRate, TaxAmount = m.Tax, Total = m.Amount + m.Tax,
            };
        }).ToList();
        inv.SubTotal = gross;
        inv.DiscountTotal = discount;
        inv.TaxTotal = inv.Lines.Sum(l => l.TaxAmount);
        (inv.GrandTotal, inv.RoundOff) = Money.RoundToRupee(inv.SubTotal - inv.DiscountTotal + inv.TaxTotal);
    }

    private static void Snapshot(SalesInvoice inv, Customer c)
    {
        inv.BillingName = c.Name;
        inv.BillingAddress = PostalAddress(c);
        inv.BillingTaxId = c.TaxId;
        inv.BillingState = c.State;
        inv.BillingCountry = c.Country;
    }

    /// <summary>The customer's address as printed: street, "city PIN", state, country, one per line (null if none).</summary>
    public static string? PostalAddress(Customer c)
    {
        var cityLine = string.Join(" ", new[] { c.City, c.PostalCode }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var parts = new[] { c.Address, cityLine, c.State, c.Country }.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        return parts.Count == 0 ? null : string.Join(Environment.NewLine, parts);
    }

    private async Task<SalesInvoice> LoadAsync(Guid id, CancellationToken ct) =>
        await db.SalesInvoices.AsNoTracking()
            .Include(x => x.Customer).Include(x => x.CustomerPo).Include(x => x.Store).Include(x => x.DeliveryChallan)
            .Include(x => x.Lines.OrderBy(l => l.LineNo)).ThenInclude(l => l.Product!).ThenInclude(p => p.Uom)
            .AsSplitQuery().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Invoice not found.");

    private async Task<CompanyDto> CompanyAsync(CancellationToken ct) =>
        await db.Organizations.AsNoTracking().Where(o => o.Id == tenant.OrganizationId)
            .Select(o => new CompanyDto(o.Name, o.Address, o.State, o.Phone, o.Email, o.TaxId, o.City, o.PostalCode)).SingleAsync(ct);

    /// <summary>
    /// Different states (both known) = inter-state supply: IGST. Otherwise CGST + SGST. The party's country decides whether its
    /// state is read as an Indian one, so a foreign "GA" (Georgia) or "TN" (Tennessee) never becomes Goa or Tamil Nadu.
    /// </summary>
    public static bool IsInterState(string? companyState, string? partyState, string? partyCountry) =>
        IndianStates.Normalize(companyState) is { } company && IndianStates.Normalize(partyState, partyCountry) is { } party
        && !string.Equals(company, party, StringComparison.OrdinalIgnoreCase);

    private static SalesInvoiceDto ToDto(SalesInvoice i, string? companyState) => new(i.Id, i.Number, i.Status, i.InvoiceDate, i.DueDate,
        i.CustomerId, i.Customer!.Name, i.CustomerPoId, i.CustomerPo?.Number, i.CustomerPo?.CustomerPoNo,
        i.StoreId, i.Store!.Name, i.BillingName, i.BillingAddress, i.BillingTaxId, i.BillingState, i.ShippingAddress, i.Remarks,
        i.SubTotal, i.DiscountTotal, i.TaxTotal, i.RoundOff, i.GrandTotal, i.CostOfGoods,
        i.InvoiceType == InvoiceType.Export || IsInterState(companyState, i.BillingState, i.BillingCountry), AmountInWords.Rupees(i.GrandTotal),
        i.Lines.GroupBy(l => l.TaxRate).OrderBy(g => g.Key).Select(g => new TaxSummaryRow(g.Key, g.Sum(l => l.Amount), g.Sum(l => l.TaxAmount))).ToList(),
        i.CreatedAt, i.SubmittedAt, i.CancelledAt,
        i.Lines.OrderBy(l => l.LineNo).Select(l => new SalesInvoiceLineDto(l.LineNo, l.ProductId, l.Product!.Sku, l.Product.Name,
            l.Product.Uom?.Code, l.HsnCode, l.CustomerPoLineId, l.Quantity, l.Rate, l.DiscountPercent, l.Amount, l.TaxRate,
            l.TaxAmount, l.Total, l.CostRate, l.Product.StockQuantity, l.DeliveryChallanLineId, l.ForeignRate, l.Id, l.ReturnedQty,
            l.CreditedAmount)).ToList(),
        i.DeliveryChallanId, i.DeliveryChallan?.Number, i.InvoiceType,
        i.InvoiceType == InvoiceType.Export
            ? new ExportDetailsDto(i.CurrencyCode!, i.ExchangeRate!.Value, i.ExportTaxMode!, i.PortOfLoading, i.PortOfDischarge,
                i.DestinationCountry, i.ShippingBillNo, i.ShippingBillDate,
                Money.R2(i.Lines.Sum(l => l.Quantity * (l.ForeignRate ?? 0) * (100 - l.DiscountPercent) / 100)),
                Money.R2(i.GrandTotal / i.ExchangeRate.Value))
            : null);
}
