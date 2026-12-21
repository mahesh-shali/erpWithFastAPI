using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

/// <summary>Accounts › Vouchers › Journal Vouchers. In every plan, like the General Ledger. A saved voucher is only ever cancelled.</summary>
[ApiController]
[Route("api/journal-vouchers")]
public class JournalVouchersController(IJournalService journal) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.JournalVouchers)]
    public Task<PagedResult<JournalVoucherSummaryDto>> List([FromQuery] string? status, [FromQuery] string? search, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25, CancellationToken ct = default) => journal.ListAsync(status, search, page, pageSize, ct);

    [HttpGet("{id:guid}"), RequirePage(PageKeys.JournalVouchers)]
    public Task<JournalVoucherDto> Get(Guid id, CancellationToken ct) => journal.GetAsync(id, ct);

    [HttpPost, RequirePage(PageKeys.JournalVouchers, PageAction.Write)]
    public async Task<ActionResult<JournalVoucherDto>> Create(CreateJournalVoucherRequest req, CancellationToken ct)
    {
        var v = await journal.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = v.Id }, v);
    }

    [HttpPost("{id:guid}/cancel"), RequirePage(PageKeys.JournalVouchers, PageAction.Delete)]
    public Task<JournalVoucherDto> Cancel(Guid id, CancellationToken ct) => journal.CancelAsync(id, ct);

    /// <summary>The ledgers a line can be on: everything but bank accounts and cash boxes.</summary>
    [HttpGet("ledgers"), RequirePage(PageKeys.JournalVouchers)]
    public Task<JournalLedgersDto> Ledgers(CancellationToken ct) => journal.LedgersAsync(ct);

    [HttpPost("ledgers"), RequirePage(PageKeys.JournalVouchers, PageAction.Write)]
    public Task<JournalLedgerDto> CreateLedger(UpsertLedgerAccountRequest req, CancellationToken ct) => journal.SaveLedgerAsync(null, req, ct);

    [HttpPut("ledgers/{id:guid}"), RequirePage(PageKeys.JournalVouchers, PageAction.Update)]
    public Task<JournalLedgerDto> UpdateLedger(Guid id, UpsertLedgerAccountRequest req, CancellationToken ct) => journal.SaveLedgerAsync(id, req, ct);

    [HttpDelete("ledgers/{id:guid}"), RequirePage(PageKeys.JournalVouchers, PageAction.Delete)]
    public async Task<IActionResult> DeleteLedger(Guid id, CancellationToken ct) { await journal.DeleteLedgerAsync(id, ct); return NoContent(); }
}
