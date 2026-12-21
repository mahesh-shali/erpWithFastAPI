using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Erp.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

/// <summary>Master › Engineering › Materials. Read also from Items (the item form picks one) and Bills of Materials.</summary>
[ApiController]
[Route("api/materials")]
public class MaterialsController(IEngineeringMasterService masters) : ControllerBase
{
    [HttpGet, RequireAnyPage(PageKeys.Materials, PageKeys.Products, PageKeys.BillOfMaterials)]
    public Task<IReadOnlyList<MaterialDto>> List([FromQuery] bool activeOnly = false, CancellationToken ct = default) =>
        masters.MaterialsAsync(activeOnly, ct);

    [HttpPost, RequirePage(PageKeys.Materials, PageAction.Write)]
    public async Task<ActionResult<MaterialDto>> Create(UpsertMaterialRequest req, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await masters.CreateMaterialAsync(req, ct));

    [HttpPut("{id:guid}"), RequirePage(PageKeys.Materials, PageAction.Update)]
    public Task<MaterialDto> Update(Guid id, UpsertMaterialRequest req, CancellationToken ct) => masters.UpdateMaterialAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.Materials, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await masters.DeleteMaterialAsync(id, ct); return NoContent(); }
}

/// <summary>Master › Engineering › Processes. Read also from Bills of Materials (routing) and the Machine Register.</summary>
[ApiController]
[Route("api/processes")]
public class ProcessesController(IEngineeringMasterService masters) : ControllerBase
{
    [HttpGet, RequireAnyPage(PageKeys.Processes, PageKeys.BillOfMaterials, PageKeys.Machines)]
    public Task<IReadOnlyList<ProcessDto>> List([FromQuery] bool activeOnly = false, CancellationToken ct = default) =>
        masters.ProcessesAsync(activeOnly, ct);

    [HttpPost, RequirePage(PageKeys.Processes, PageAction.Write)]
    public async Task<ActionResult<ProcessDto>> Create(UpsertProcessRequest req, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await masters.CreateProcessAsync(req, ct));

    [HttpPut("{id:guid}"), RequirePage(PageKeys.Processes, PageAction.Update)]
    public Task<ProcessDto> Update(Guid id, UpsertProcessRequest req, CancellationToken ct) => masters.UpdateProcessAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.Processes, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await masters.DeleteProcessAsync(id, ct); return NoContent(); }
}
