using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Erp.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

/// <summary>
/// Production › Engineering › Bill of Materials. Activate / obsolete / revise need Update; the requirements of the active BOM
/// are read by Work Orders too ("Fill from BOM").
/// </summary>
[ApiController]
[Route("api/boms")]
public class BomsController(IBomService boms) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.BillOfMaterials)]
    public Task<PagedResult<BomSummaryDto>> List([FromQuery] string? status, [FromQuery] Guid? productId, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default) =>
        boms.ListAsync(status, productId, search, page, pageSize, ct);

    [HttpGet("{id:guid}"), RequirePage(PageKeys.BillOfMaterials)]
    public Task<BomDto> Get(Guid id, CancellationToken ct) => boms.GetAsync(id, ct);

    /// <summary>What a work order for <paramref name="quantity"/> of the item takes from its active BOM.</summary>
    [HttpGet("requirements"), RequireAnyPage(PageKeys.BillOfMaterials, PageKeys.WorkOrders)]
    public Task<BomRequirementDto> Requirements([FromQuery] Guid productId, [FromQuery] int quantity, CancellationToken ct) =>
        boms.RequirementsAsync(productId, quantity, ct);

    [HttpPost, RequirePage(PageKeys.BillOfMaterials, PageAction.Write)]
    public async Task<ActionResult<BomDto>> Create(UpsertBomRequest req, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await boms.CreateAsync(req, ct));

    [HttpPut("{id:guid}"), RequirePage(PageKeys.BillOfMaterials, PageAction.Update)]
    public Task<BomDto> Update(Guid id, UpsertBomRequest req, CancellationToken ct) => boms.UpdateAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.BillOfMaterials, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await boms.DeleteAsync(id, ct); return NoContent(); }

    [HttpPost("{id:guid}/activate"), RequirePage(PageKeys.BillOfMaterials, PageAction.Update)]
    public Task<BomDto> Activate(Guid id, CancellationToken ct) => boms.ActivateAsync(id, ct);

    [HttpPost("{id:guid}/obsolete"), RequirePage(PageKeys.BillOfMaterials, PageAction.Update)]
    public Task<BomDto> Obsolete(Guid id, CancellationToken ct) => boms.ObsoleteAsync(id, ct);

    /// <summary>A new draft revision copied from this one (Write: it creates a document).</summary>
    [HttpPost("{id:guid}/revise"), RequirePage(PageKeys.BillOfMaterials, PageAction.Write)]
    public async Task<ActionResult<BomDto>> Revise(Guid id, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await boms.ReviseAsync(id, ct));
}
