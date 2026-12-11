using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Erp.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

/// <summary>Sales › Labour Work › Labour Work Orders (GRN cum DC): Read · Write = draft · Update = edit, receive · Delete = delete draft, cancel.</summary>
[ApiController]
[Route("api/labour-work-orders")]
public class LabourWorkOrdersController(ILabourWorkOrderService orders) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.LabourWorkOrders)]
    public Task<PagedResult<LabourWorkOrderSummaryDto>> List([FromQuery] string? status, [FromQuery] Guid? customerId, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default) =>
        orders.ListAsync(status, customerId, search, page, pageSize, ct);

    /// <summary>Also for the challan screen, which picks an order and its pending lines.</summary>
    [HttpGet("{id:guid}"), RequireAnyPage(PageKeys.LabourWorkOrders, PageKeys.LabourChallans)]
    public Task<LabourWorkOrderDto> Get(Guid id, CancellationToken ct) => orders.GetAsync(id, ct);

    [HttpPost, RequirePage(PageKeys.LabourWorkOrders, PageAction.Write)]
    public async Task<ActionResult<LabourWorkOrderDto>> Create(UpsertLabourWorkOrderRequest req, CancellationToken ct)
    {
        var created = await orders.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}"), RequirePage(PageKeys.LabourWorkOrders, PageAction.Update)]
    public Task<LabourWorkOrderDto> Update(Guid id, UpsertLabourWorkOrderRequest req, CancellationToken ct) => orders.UpdateAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.LabourWorkOrders, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await orders.DeleteAsync(id, ct); return NoContent(); }

    /// <summary>Receive: the customer's material is in.</summary>
    [HttpPost("{id:guid}/submit"), RequirePage(PageKeys.LabourWorkOrders, PageAction.Update)]
    public Task<LabourWorkOrderDto> Submit(Guid id, CancellationToken ct) => orders.SubmitAsync(id, ct);

    [HttpPost("{id:guid}/cancel"), RequirePage(PageKeys.LabourWorkOrders, PageAction.Delete)]
    public Task<LabourWorkOrderDto> Cancel(Guid id, CancellationToken ct) => orders.CancelAsync(id, ct);
}

/// <summary>Sales › Labour Work › Labour Delivery Challans: Read · Write = draft · Update = edit, submit · Delete = delete draft, cancel.</summary>
[ApiController]
[Route("api/labour-challans")]
public class LabourChallansController(ILabourChallanService challans) : ControllerBase
{
    /// <summary>toInvoice=true: submitted challans with quantity not yet billed (also for the invoice screen).</summary>
    [HttpGet, RequireAnyPage(PageKeys.LabourChallans, PageKeys.LabourWorkInvoices)]
    public Task<PagedResult<LabourChallanSummaryDto>> List([FromQuery] string? status, [FromQuery] Guid? labourWorkOrderId,
        [FromQuery] bool toInvoice = false, [FromQuery] string? search = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 25,
        CancellationToken ct = default) =>
        challans.ListAsync(status, labourWorkOrderId, toInvoice, search, page, pageSize, ct);

    [HttpGet("{id:guid}"), RequireAnyPage(PageKeys.LabourChallans, PageKeys.LabourWorkInvoices)]
    public Task<LabourChallanDto> Get(Guid id, CancellationToken ct) => challans.GetAsync(id, ct);

    [HttpPost, RequirePage(PageKeys.LabourChallans, PageAction.Write)]
    public async Task<ActionResult<LabourChallanDto>> Create(UpsertLabourChallanRequest req, CancellationToken ct)
    {
        var created = await challans.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}"), RequirePage(PageKeys.LabourChallans, PageAction.Update)]
    public Task<LabourChallanDto> Update(Guid id, UpsertLabourChallanRequest req, CancellationToken ct) => challans.UpdateAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.LabourChallans, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await challans.DeleteAsync(id, ct); return NoContent(); }

    [HttpPost("{id:guid}/submit"), RequirePage(PageKeys.LabourChallans, PageAction.Update)]
    public Task<LabourChallanDto> Submit(Guid id, CancellationToken ct) => challans.SubmitAsync(id, ct);

    [HttpPost("{id:guid}/cancel"), RequirePage(PageKeys.LabourChallans, PageAction.Delete)]
    public Task<LabourChallanDto> Cancel(Guid id, CancellationToken ct) => challans.CancelAsync(id, ct);
}

/// <summary>Sales › Labour Work › Labour Work Invoices: Read · Write = draft · Update = edit, issue · Delete = delete draft, cancel.</summary>
[ApiController]
[Route("api/labour-invoices")]
public class LabourInvoicesController(ILabourInvoiceService invoices) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.LabourWorkInvoices)]
    public Task<PagedResult<LabourInvoiceSummaryDto>> List([FromQuery] string? status, [FromQuery] string? search, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25, CancellationToken ct = default) =>
        invoices.ListAsync(status, search, page, pageSize, ct);

    [HttpGet("{id:guid}"), RequirePage(PageKeys.LabourWorkInvoices)]
    public Task<LabourInvoiceDto> Get(Guid id, CancellationToken ct) => invoices.GetAsync(id, ct);

    [HttpPost, RequirePage(PageKeys.LabourWorkInvoices, PageAction.Write)]
    public async Task<ActionResult<LabourInvoiceDto>> Create(UpsertLabourInvoiceRequest req, CancellationToken ct)
    {
        var created = await invoices.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}"), RequirePage(PageKeys.LabourWorkInvoices, PageAction.Update)]
    public Task<LabourInvoiceDto> Update(Guid id, UpsertLabourInvoiceRequest req, CancellationToken ct) => invoices.UpdateAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.LabourWorkInvoices, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await invoices.DeleteAsync(id, ct); return NoContent(); }

    /// <summary>Issue: final, printable, billed.</summary>
    [HttpPost("{id:guid}/submit"), RequirePage(PageKeys.LabourWorkInvoices, PageAction.Update)]
    public Task<LabourInvoiceDto> Submit(Guid id, CancellationToken ct) => invoices.SubmitAsync(id, ct);

    [HttpPost("{id:guid}/cancel"), RequirePage(PageKeys.LabourWorkInvoices, PageAction.Delete)]
    public Task<LabourInvoiceDto> Cancel(Guid id, CancellationToken ct) => invoices.CancelAsync(id, ct);
}
