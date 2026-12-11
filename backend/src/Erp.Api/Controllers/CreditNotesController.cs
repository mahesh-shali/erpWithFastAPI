using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Erp.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

/// <summary>Sales › Invoices › Credit Notes: Read · Write = draft · Update = edit, submit · Delete = delete draft, cancel.</summary>
[ApiController]
[Route("api/credit-notes")]
public class CreditNotesController(ICreditNoteService notes) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.CreditNotes)]
    public Task<PagedResult<CreditNoteSummaryDto>> List([FromQuery] string? status, [FromQuery] string? kind, [FromQuery] Guid? customerId,
        [FromQuery] Guid? salesInvoiceId, [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 25,
        CancellationToken ct = default) =>
        notes.ListAsync(status, kind, customerId, salesInvoiceId, search, page, pageSize, ct);

    /// <summary>The customer's issued invoice lines with quantity to return or amount to credit (optionally of one invoice).</summary>
    [HttpGet("creditable"), RequirePage(PageKeys.CreditNotes)]
    public Task<IReadOnlyList<CreditNoteSourceLineDto>> Creditable([FromQuery] Guid customerId, [FromQuery] Guid? salesInvoiceId, CancellationToken ct) =>
        notes.CreditableAsync(customerId, salesInvoiceId, ct);

    [HttpGet("{id:guid}"), RequirePage(PageKeys.CreditNotes)]
    public Task<CreditNoteDto> Get(Guid id, CancellationToken ct) => notes.GetAsync(id, ct);

    [HttpPost, RequirePage(PageKeys.CreditNotes, PageAction.Write)]
    public async Task<ActionResult<CreditNoteDto>> Create(UpsertCreditNoteRequest req, CancellationToken ct)
    {
        var created = await notes.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}"), RequirePage(PageKeys.CreditNotes, PageAction.Update)]
    public Task<CreditNoteDto> Update(Guid id, UpsertCreditNoteRequest req, CancellationToken ct) => notes.UpdateAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.CreditNotes, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await notes.DeleteAsync(id, ct); return NoContent(); }

    /// <summary>Submit: a Sales Return brings the goods back into the store.</summary>
    [HttpPost("{id:guid}/submit"), RequirePage(PageKeys.CreditNotes, PageAction.Update)]
    public Task<CreditNoteDto> Submit(Guid id, CancellationToken ct) => notes.SubmitAsync(id, ct);

    [HttpPost("{id:guid}/cancel"), RequirePage(PageKeys.CreditNotes, PageAction.Delete)]
    public Task<CreditNoteDto> Cancel(Guid id, CancellationToken ct) => notes.CancelAsync(id, ct);
}
