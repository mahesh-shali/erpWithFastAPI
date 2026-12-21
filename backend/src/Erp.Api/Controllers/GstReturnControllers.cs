using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

/// <summary>Reports › GSTR-1. Needs the plan too (402 without).</summary>
[ApiController]
[Route("api/gstr1")]
public class Gstr1Controller(IGstr1Service gstr1) : ControllerBase
{
    /// <param name="month">yyyy-MM.</param>
    [HttpGet, RequirePage(PageKeys.Gstr1)]
    public Task<Gstr1Dto> Get([FromQuery] string month, CancellationToken ct) => gstr1.GetAsync(month, ct);

    [HttpGet("file"), RequirePage(PageKeys.Gstr1)]
    public Task<ExportFileDto> File([FromQuery] string month, CancellationToken ct) => gstr1.FileAsync(month, ct);
}

/// <summary>Reports › Tally Upload. Needs the plan too (402 without).</summary>
[ApiController]
[Route("api/tally")]
public class TallyController(ITallyService tally) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.TallyUpload)]
    public Task<TallyPreviewDto> Get([FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) => tally.PreviewAsync(from, to, ct);

    /// <param name="kind">masters (ledgers) or vouchers.</param>
    [HttpGet("file"), RequirePage(PageKeys.TallyUpload)]
    public Task<ExportFileDto> File([FromQuery] string kind, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        tally.FileAsync(kind, from, to, ct);
}
