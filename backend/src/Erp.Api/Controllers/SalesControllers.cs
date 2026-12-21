using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Erp.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Controllers;

// Sales flow: Customer P.O. -> Work Order (production) -> Sales Invoice (+ print).
// Rights (like Stock Entries): Read = list/view · Write = create · Update = edit, confirm/submit · Delete = delete draft, cancel.

/// <summary>Sales › Orders › Quotations. Approving is on Planning › Authorisation (type "quotation").</summary>
[ApiController]
[Route("api/quotations")]
public class QuotationsController(IQuotationService quotations) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.Quotations)]
    public Task<PagedResult<QuotationSummaryDto>> List([FromQuery] string? status, [FromQuery] string? approval, [FromQuery] Guid? customerId,
        [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default) =>
        quotations.ListAsync(status, approval, customerId, search, page, pageSize, ct);

    /// <summary>Also readable by approvers and from the Customer P.O. screen (a P.O. is made from a quotation).</summary>
    [HttpGet("{id:guid}"), RequireAnyPage(PageKeys.Quotations, PageKeys.CustomerPos, PageKeys.Authorisation)]
    public Task<QuotationDto> Get(Guid id, CancellationToken ct) => quotations.GetAsync(id, ct);

    [HttpPost, RequirePage(PageKeys.Quotations, PageAction.Write)]
    public async Task<ActionResult<QuotationDto>> Create(UpsertQuotationRequest req, CancellationToken ct)
    {
        var q = await quotations.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = q.Id }, q);
    }

    [HttpPut("{id:guid}"), RequirePage(PageKeys.Quotations, PageAction.Update)]
    public Task<QuotationDto> Update(Guid id, UpsertQuotationRequest req, CancellationToken ct) => quotations.UpdateAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.Quotations, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await quotations.DeleteAsync(id, ct); return NoContent(); }

    [HttpPost("{id:guid}/lost"), RequirePage(PageKeys.Quotations, PageAction.Update)]
    public Task<QuotationDto> MarkLost(Guid id, MarkQuotationLostRequest req, CancellationToken ct) =>
        quotations.MarkLostAsync(id, req.Reason, ct);
}

[ApiController]
[Route("api/customer-pos")]
public class CustomerPosController(ICustomerPoService pos) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.CustomerPos)]
    public Task<PagedResult<CustomerPoSummaryDto>> List([FromQuery] string? status, [FromQuery] string? approval, [FromQuery] Guid? customerId,
        [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default) =>
        pos.ListAsync(status, approval, customerId, search, page, pageSize, ct);

    /// <summary>Also readable from the Work Orders, Delivery Challans, Proforma and Sales Invoices screens, which are raised against a P.O., and by approvers.</summary>
    [HttpGet("{id:guid}"), RequireAnyPage(PageKeys.CustomerPos, PageKeys.WorkOrders, PageKeys.DeliveryChallans, PageKeys.SalesInvoices,
        PageKeys.ProformaInvoices, PageKeys.Authorisation)]
    public Task<CustomerPoDto> Get(Guid id, CancellationToken ct) => pos.GetAsync(id, ct);

    [HttpPost, RequirePage(PageKeys.CustomerPos, PageAction.Write)]
    public async Task<ActionResult<CustomerPoDto>> Create(UpsertCustomerPoRequest req, CancellationToken ct)
    {
        var po = await pos.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = po.Id }, po);
    }

    [HttpPut("{id:guid}"), RequirePage(PageKeys.CustomerPos, PageAction.Update)]
    public Task<CustomerPoDto> Update(Guid id, UpsertCustomerPoRequest req, CancellationToken ct) => pos.UpdateAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.CustomerPos, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await pos.DeleteAsync(id, ct); return NoContent(); }

    /// <summary>The P.O. rendered with a print format. format = "built-in" or a print template id (null = the page's default).</summary>
    [HttpGet("{id:guid}/print"), RequirePage(PageKeys.CustomerPos)]
    public Task<DocumentPrintDto> Print(Guid id, [FromQuery] string? format, [FromServices] IDocumentPrintService printing,
        CancellationToken ct) => printing.CustomerPoAsync(id, format, ct);

    [HttpPost("{id:guid}/cancel"), RequirePage(PageKeys.CustomerPos, PageAction.Delete)]
    public Task<CustomerPoDto> Cancel(Guid id, CancellationToken ct) => pos.CancelAsync(id, ct);

    /// <summary>Contract review (checklist + Accepted / Accepted with Deviations / Not Accepted) of a confirmed P.O.</summary>
    [HttpPut("{id:guid}/contract-review"), RequirePage(PageKeys.CustomerPos, PageAction.Update)]
    public Task<CustomerPoDto> ContractReview(Guid id, ChecklistResultRequest req, CancellationToken ct) =>
        pos.RecordContractReviewAsync(id, req, ct);

    /// <summary>Risk analysis (checklist + Low / Medium / High) after an accepting contract review.</summary>
    [HttpPut("{id:guid}/risk-analysis"), RequirePage(PageKeys.CustomerPos, PageAction.Update)]
    public Task<CustomerPoDto> RiskAnalysis(Guid id, ChecklistResultRequest req, CancellationToken ct) =>
        pos.RecordRiskAnalysisAsync(id, req, ct);
}

[ApiController]
[Route("api/work-orders")]
public class WorkOrdersController(IWorkOrderService wos) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.WorkOrders)]
    public Task<PagedResult<WorkOrderSummaryDto>> List([FromQuery] string? status, [FromQuery] Guid? customerPoId, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default) =>
        wos.ListAsync(status, customerPoId, search, page, pageSize, ct);

    [HttpGet("{id:guid}"), RequirePage(PageKeys.WorkOrders)]
    public Task<WorkOrderDto> Get(Guid id, CancellationToken ct) => wos.GetAsync(id, ct);

    /// <summary>The work order (job sheet) rendered with a print format. format = "built-in" or a print template id.</summary>
    [HttpGet("{id:guid}/print"), RequirePage(PageKeys.WorkOrders)]
    public Task<DocumentPrintDto> Print(Guid id, [FromQuery] string? format, [FromServices] IDocumentPrintService printing,
        CancellationToken ct) => printing.WorkOrderAsync(id, format, ct);

    [HttpPost, RequirePage(PageKeys.WorkOrders, PageAction.Write)]
    public async Task<ActionResult<WorkOrderDto>> Create(UpsertWorkOrderRequest req, CancellationToken ct)
    {
        var w = await wos.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = w.Id }, w);
    }

    [HttpPut("{id:guid}"), RequirePage(PageKeys.WorkOrders, PageAction.Update)]
    public Task<WorkOrderDto> Update(Guid id, UpsertWorkOrderRequest req, CancellationToken ct) => wos.UpdateAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.WorkOrders, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await wos.DeleteAsync(id, ct); return NoContent(); }

    /// <summary>Completes production: materials out, finished item in (needs Update).</summary>
    [HttpPost("{id:guid}/submit"), RequirePage(PageKeys.WorkOrders, PageAction.Update)]
    public Task<WorkOrderDto> Submit(Guid id, CancellationToken ct) => wos.SubmitAsync(id, ct);

    [HttpPost("{id:guid}/cancel"), RequirePage(PageKeys.WorkOrders, PageAction.Delete)]
    public Task<WorkOrderDto> Cancel(Guid id, CancellationToken ct) => wos.CancelAsync(id, ct);
}

[ApiController]
[Route("api/sales-invoices")]
public class SalesInvoicesController(ISalesInvoiceService invoices) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.SalesInvoices)]
    public Task<PagedResult<SalesInvoiceSummaryDto>> List([FromQuery] string? status, [FromQuery] Guid? customerId,
        [FromQuery] Guid? customerPoId, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 25, [FromQuery] string? type = null, CancellationToken ct = default) =>
        invoices.ListAsync(status, customerId, customerPoId, search, page, pageSize, ct, type);

    [HttpGet("{id:guid}"), RequirePage(PageKeys.SalesInvoices)]
    public Task<SalesInvoiceDto> Get(Guid id, CancellationToken ct) => invoices.GetAsync(id, ct);

    /// <summary>Company + invoice, for the print layout. format = "built-in" or a print template id (null = the usual one).</summary>
    [HttpGet("{id:guid}/print"), RequirePage(PageKeys.SalesInvoices)]
    public Task<InvoicePrintDto> Print(Guid id, [FromQuery] string? format, CancellationToken ct) => invoices.PrintAsync(id, format, ct);

    [HttpPost, RequirePage(PageKeys.SalesInvoices, PageAction.Write)]
    public async Task<ActionResult<SalesInvoiceDto>> Create(UpsertSalesInvoiceRequest req, CancellationToken ct)
    {
        var inv = await invoices.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = inv.Id }, inv);
    }

    [HttpPut("{id:guid}"), RequirePage(PageKeys.SalesInvoices, PageAction.Update)]
    public Task<SalesInvoiceDto> Update(Guid id, UpsertSalesInvoiceRequest req, CancellationToken ct) => invoices.UpdateAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.SalesInvoices, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await invoices.DeleteAsync(id, ct); return NoContent(); }

    /// <summary>Issues the invoice: stock goes out, the P.O. is updated (needs Update).</summary>
    [HttpPost("{id:guid}/submit"), RequirePage(PageKeys.SalesInvoices, PageAction.Update)]
    public Task<SalesInvoiceDto> Submit(Guid id, CancellationToken ct) => invoices.SubmitAsync(id, ct);

    [HttpPost("{id:guid}/cancel"), RequirePage(PageKeys.SalesInvoices, PageAction.Delete)]
    public Task<SalesInvoiceDto> Cancel(Guid id, CancellationToken ct) => invoices.CancelAsync(id, ct);
}

[ApiController]
[Route("api/stock/details")]
public class StockDetailsController(IStockDetailsService details) : ControllerBase
{
    /// <param name="attention">Only items whose available stock is below the reorder level (or none / short).</param>
    [HttpGet, RequirePage(PageKeys.StockDetails)]
    public Task<StockDetailsResult> List([FromQuery] string? search, [FromQuery] string? itemType, [FromQuery] bool attention = false,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default) =>
        details.ListAsync(search, itemType, attention, page, pageSize, ct);

    [HttpGet("{productId:guid}"), RequirePage(PageKeys.StockDetails)]
    public Task<StockItemDetailsDto> Item(Guid productId, CancellationToken ct) => details.ItemAsync(productId, ct);
}

/// <summary>Pickers for the sales screens: whoever can open one of them may list customers and P.O.s to choose from.</summary>
[ApiController]
[Route("api/sales/lookups")]
public class SalesLookupsController(ErpDbContext db) : ControllerBase
{
    [HttpGet("customers"), RequireAnyPage(PageKeys.CustomerPos, PageKeys.SalesInvoices, PageKeys.Customers, PageKeys.Quotations,
        PageKeys.Enquiries, PageKeys.Leads, PageKeys.CreditNotes, PageKeys.LabourWorkOrders, PageKeys.Receipts)]
    public async Task<IReadOnlyList<CustomerDto>> Customers(CancellationToken ct) =>
        await db.Customers.AsNoTracking().OrderBy(c => c.Name).Take(1000)
            .Select(c => new CustomerDto(c.Id, c.Name, c.Email, c.City, c.Country, c.Phone, c.ContactPerson, c.TaxId, c.Address,
                c.State, c.PostalCode, c.PaymentTermsDays))
            .ToListAsync(ct);

    /// <summary>
    /// Confirmed P.O.s that work orders, delivery challans and invoices can be raised against: not those on hold with an
    /// amendment waiting for authorisation.
    /// </summary>
    [HttpGet("open-pos"), RequireAnyPage(PageKeys.CustomerPos, PageKeys.WorkOrders, PageKeys.DeliveryChallans, PageKeys.SalesInvoices,
        PageKeys.ProformaInvoices)]
    public async Task<IReadOnlyList<DocumentLinkDto>> OpenPos([FromQuery] Guid? customerId, CancellationToken ct) =>
        await db.CustomerPos.AsNoTracking().Where(p => p.Status == CustomerPoStatus.Confirmed && p.ApprovalStatus == ApprovalStatus.Authorized
                && (customerId == null || p.CustomerId == customerId))
            .OrderByDescending(p => p.PoDate).ThenByDescending(p => p.Number).Take(500)
            .Select(p => new DocumentLinkDto(p.Id, p.Number, p.Status, p.PoDate, p.GrandTotal, p.Customer!.Name + " · " + p.CustomerPoNo))
            .ToListAsync(ct);
}

/// <summary>
/// Settings › Company: the organization's name, address and tax number, printed on invoices.
/// Everyone in the organization may read it; only SuperAdmin and Admin may change it.
/// </summary>
[ApiController]
[Route("api/company")]
[Authorize]
public class CompanyController(ErpDbContext db, ITenantContext tenant) : ControllerBase
{
    [HttpGet]
    public async Task<CompanyDto> Get(CancellationToken ct) =>
        await db.Organizations.AsNoTracking().Where(o => o.Id == tenant.OrganizationId)
            .Select(o => new CompanyDto(o.Name, o.Address, o.State, o.Phone, o.Email, o.TaxId, o.City, o.PostalCode)).SingleAsync(ct);

    [HttpPut, Authorize(Roles = $"{Roles.SuperAdmin},{Roles.Admin}")]
    public async Task<CompanyDto> Update(UpdateCompanyRequest req, CancellationToken ct)
    {
        var o = await db.Organizations.SingleAsync(x => x.Id == tenant.OrganizationId, ct);
        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        o.Name = req.Name.Trim();
        (o.Address, o.State, o.Phone, o.Email, o.TaxId) = (Clean(req.Address), IndianStates.Normalize(req.State), Clean(req.Phone), Clean(req.Email),
            Clean(req.TaxId)?.ToUpperInvariant());
        // Left out (older clients don't know them) = unchanged; blank = cleared.
        if (req.City is not null) o.City = Clean(req.City);
        if (req.PostalCode is not null) o.PostalCode = Clean(req.PostalCode);
        await db.SaveChangesAsync(ct);
        return new CompanyDto(o.Name, o.Address, o.State, o.Phone, o.Email, o.TaxId, o.City, o.PostalCode);
    }
}

[ApiController]
[Route("api/delivery-challans")]
public class DeliveryChallansController(IDeliveryChallanService challans) : ControllerBase
{
    /// <summary>toInvoice=true: submitted challans with goods not yet invoiced (also readable from Sales Invoices).</summary>
    [HttpGet, RequireAnyPage(PageKeys.DeliveryChallans, PageKeys.SalesInvoices)]
    public Task<PagedResult<DeliveryChallanSummaryDto>> List([FromQuery] string? status, [FromQuery] Guid? customerPoId,
        [FromQuery] bool toInvoice = false, [FromQuery] string? search = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 25,
        CancellationToken ct = default) => challans.ListAsync(status, customerPoId, toInvoice, search, page, pageSize, ct);

    /// <summary>Also readable from Sales Invoices, which bill a challan.</summary>
    [HttpGet("{id:guid}"), RequireAnyPage(PageKeys.DeliveryChallans, PageKeys.SalesInvoices)]
    public Task<DeliveryChallanDto> Get(Guid id, CancellationToken ct) => challans.GetAsync(id, ct);

    [HttpPost, RequirePage(PageKeys.DeliveryChallans, PageAction.Write)]
    public async Task<ActionResult<DeliveryChallanDto>> Create(UpsertDeliveryChallanRequest req, CancellationToken ct)
    {
        var dc = await challans.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = dc.Id }, dc);
    }

    [HttpPut("{id:guid}"), RequirePage(PageKeys.DeliveryChallans, PageAction.Update)]
    public Task<DeliveryChallanDto> Update(Guid id, UpsertDeliveryChallanRequest req, CancellationToken ct) => challans.UpdateAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.DeliveryChallans, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await challans.DeleteAsync(id, ct); return NoContent(); }

    /// <summary>The goods leave the store and the P.O.'s dispatched quantity goes up (needs Update).</summary>
    [HttpPost("{id:guid}/submit"), RequirePage(PageKeys.DeliveryChallans, PageAction.Update)]
    public Task<DeliveryChallanDto> Submit(Guid id, CancellationToken ct) => challans.SubmitAsync(id, ct);

    [HttpPost("{id:guid}/cancel"), RequirePage(PageKeys.DeliveryChallans, PageAction.Delete)]
    public Task<DeliveryChallanDto> Cancel(Guid id, CancellationToken ct) => challans.CancelAsync(id, ct);
}
