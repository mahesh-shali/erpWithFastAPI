using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

/// <summary>Master › General › Excel Upload. The rights on the master's own page are checked by the service as well.</summary>
[ApiController]
[Route("api/master-upload")]
public class MasterUploadController(IMasterUploadService upload) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.MasterUpload)]
    public Task<IReadOnlyList<UploadKindDto>> Kinds(CancellationToken ct) => upload.KindsAsync(ct);

    /// <summary>An empty workbook to fill in, or (<c>data=true</c>) one with the records that are there now.</summary>
    [HttpGet("{kind}/file"), RequirePage(PageKeys.MasterUpload)]
    public Task<ExportFileDto> Download(string kind, [FromQuery] bool data, CancellationToken ct) => upload.FileAsync(kind, data, ct);

    [HttpPost("{kind}"), RequirePage(PageKeys.MasterUpload, PageAction.Write), RequestSizeLimit(MasterUploadService.MaxRequestBytes)]
    public Task<MasterUploadResultDto> Upload(string kind, MasterUploadRequest req, CancellationToken ct) => upload.UploadAsync(kind, req, ct);
}
