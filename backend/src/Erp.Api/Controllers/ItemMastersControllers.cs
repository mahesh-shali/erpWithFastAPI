using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Erp.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

/// <summary>Master › Inventory › Categories. Read also from Items (the item form picks from it).</summary>
[ApiController]
[Route("api/item-categories")]
public class ItemCategoriesController(IItemMasterService masters) : ControllerBase
{
    [HttpGet, RequireAnyPage(PageKeys.Categories, PageKeys.Products)]
    public Task<IReadOnlyList<ItemCategoryDto>> List([FromQuery] bool activeOnly = false, CancellationToken ct = default) =>
        masters.CategoriesAsync(activeOnly, ct);

    [HttpPost, RequirePage(PageKeys.Categories, PageAction.Write)]
    public async Task<ActionResult<ItemCategoryDto>> Create(UpsertItemCategoryRequest req, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await masters.CreateCategoryAsync(req, ct));

    [HttpPut("{id:guid}"), RequirePage(PageKeys.Categories, PageAction.Update)]
    public Task<ItemCategoryDto> Update(Guid id, UpsertItemCategoryRequest req, CancellationToken ct) => masters.UpdateCategoryAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.Categories, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await masters.DeleteCategoryAsync(id, ct); return NoContent(); }
}

/// <summary>Master › Inventory › HSN / SAC codes. Read also from Items (picking a code fills the GST %).</summary>
[ApiController]
[Route("api/hsn-codes")]
public class HsnCodesController(IItemMasterService masters) : ControllerBase
{
    [HttpGet, RequireAnyPage(PageKeys.HsnCodes, PageKeys.Products)]
    public Task<IReadOnlyList<HsnCodeDto>> List([FromQuery] bool activeOnly = false, [FromQuery] string? search = null,
        CancellationToken ct = default) => masters.HsnCodesAsync(activeOnly, search, ct);

    [HttpPost, RequirePage(PageKeys.HsnCodes, PageAction.Write)]
    public async Task<ActionResult<HsnCodeDto>> Create(UpsertHsnCodeRequest req, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, await masters.CreateHsnCodeAsync(req, ct));

    /// <summary><c>applyToItems</c>: the items with this code get its GST %.</summary>
    [HttpPut("{id:guid}"), RequirePage(PageKeys.HsnCodes, PageAction.Update)]
    public Task<HsnCodeDto> Update(Guid id, UpsertHsnCodeRequest req, CancellationToken ct) => masters.UpdateHsnCodeAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.HsnCodes, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await masters.DeleteHsnCodeAsync(id, ct); return NoContent(); }
}
