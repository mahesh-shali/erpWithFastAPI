using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Erp.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

/// <summary>Sales › Invoices › Proforma Invoices: Read · Write = draft · Update = edit, issue · Delete = delete draft, cancel.</summary>
[ApiController]
[Route("api/proforma-invoices")]
public class ProformaInvoicesController(IProformaInvoiceService proformas) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.ProformaInvoices)]
    public Task<PagedResult<ProformaInvoiceSummaryDto>> List([FromQuery] string? status, [FromQuery] Guid? customerPoId,
        [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default) =>
        proformas.ListAsync(status, customerPoId, search, page, pageSize, ct);

    [HttpGet("{id:guid}"), RequirePage(PageKeys.ProformaInvoices)]
    public Task<ProformaInvoiceDto> Get(Guid id, CancellationToken ct) => proformas.GetAsync(id, ct);

    [HttpPost, RequirePage(PageKeys.ProformaInvoices, PageAction.Write)]
    public async Task<ActionResult<ProformaInvoiceDto>> Create(UpsertProformaInvoiceRequest req, CancellationToken ct)
    {
        var created = await proformas.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}"), RequirePage(PageKeys.ProformaInvoices, PageAction.Update)]
    public Task<ProformaInvoiceDto> Update(Guid id, UpsertProformaInvoiceRequest req, CancellationToken ct) => proformas.UpdateAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.ProformaInvoices, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await proformas.DeleteAsync(id, ct); return NoContent(); }

    /// <summary>Issue: final, printable, sent to the customer.</summary>
    [HttpPost("{id:guid}/submit"), RequirePage(PageKeys.ProformaInvoices, PageAction.Update)]
    public Task<ProformaInvoiceDto> Submit(Guid id, CancellationToken ct) => proformas.SubmitAsync(id, ct);

    [HttpPost("{id:guid}/cancel"), RequirePage(PageKeys.ProformaInvoices, PageAction.Delete)]
    public Task<ProformaInvoiceDto> Cancel(Guid id, CancellationToken ct) => proformas.CancelAsync(id, ct);
}
