using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Erp.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

/// <summary>Maintenance › Machine Register.</summary>
[ApiController]
[Route("api/machines")]
public class MachinesController(IGeneralMasterService masters) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.Machines, PageAction.Read)]
    public Task<IReadOnlyList<MachineDto>> List([FromQuery] bool activeOnly = false, CancellationToken ct = default) =>
        masters.MachinesAsync(activeOnly, ct);

    [HttpPost, RequirePage(PageKeys.Machines, PageAction.Write)]
    public async Task<ActionResult<MachineDto>> Create(UpsertMachineRequest req, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await masters.SaveMachineAsync(null, req, ct));

    [HttpPut("{id:guid}"), RequirePage(PageKeys.Machines, PageAction.Update)]
    public Task<MachineDto> Update(Guid id, UpsertMachineRequest req, CancellationToken ct) => masters.SaveMachineAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.Machines, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await masters.DeleteMachineAsync(id, ct); return NoContent(); }
}

/// <summary>Master › General › Rejection Reasons. Read also from Incoming Inspection (the reason field suggests them).</summary>
[ApiController]
[Route("api/rejection-reasons")]
public class RejectionReasonsController(IGeneralMasterService masters) : ControllerBase
{
    [HttpGet, RequireAnyPage(PageKeys.RejectionReasons, PageKeys.IncomingInspection)]
    public Task<IReadOnlyList<RejectionReasonDto>> List([FromQuery] bool activeOnly = false, CancellationToken ct = default) =>
        masters.RejectionReasonsAsync(activeOnly, ct);

    [HttpPost, RequirePage(PageKeys.RejectionReasons, PageAction.Write)]
    public async Task<ActionResult<RejectionReasonDto>> Create(UpsertRejectionReasonRequest req, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await masters.SaveRejectionReasonAsync(null, req, ct));

    [HttpPut("{id:guid}"), RequirePage(PageKeys.RejectionReasons, PageAction.Update)]
    public Task<RejectionReasonDto> Update(Guid id, UpsertRejectionReasonRequest req, CancellationToken ct) =>
        masters.SaveRejectionReasonAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.RejectionReasons, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await masters.DeleteRejectionReasonAsync(id, ct); return NoContent(); }
}

/// <summary>Master › General › Terms &amp; Conditions. Read also from the documents that offer them.</summary>
[ApiController]
[Route("api/terms")]
public class TermsController(IGeneralMasterService masters) : ControllerBase
{
    [HttpGet, RequireAnyPage(PageKeys.Terms, PageKeys.Quotations, PageKeys.ProformaInvoices, PageKeys.PurchaseOrders)]
    public Task<IReadOnlyList<StandardTermDto>> List([FromQuery] string? kind, [FromQuery] bool activeOnly = false, CancellationToken ct = default) =>
        masters.TermsAsync(kind, activeOnly, ct);

    [HttpPost, RequirePage(PageKeys.Terms, PageAction.Write)]
    public async Task<ActionResult<StandardTermDto>> Create(UpsertStandardTermRequest req, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await masters.SaveTermAsync(null, req, ct));

    [HttpPut("{id:guid}"), RequirePage(PageKeys.Terms, PageAction.Update)]
    public Task<StandardTermDto> Update(Guid id, UpsertStandardTermRequest req, CancellationToken ct) => masters.SaveTermAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.Terms, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await masters.DeleteTermAsync(id, ct); return NoContent(); }
}
