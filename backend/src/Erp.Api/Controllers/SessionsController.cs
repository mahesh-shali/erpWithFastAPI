using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

/// <summary>Master › Active Sessions (a user's own devices are under api/auth/sessions).</summary>
[ApiController]
[Route("api/sessions")]
public class SessionsController(ISessionAdminService sessions) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.Sessions, PageAction.Read)]
    public Task<PagedResult<OrgSessionDto>> List(CancellationToken ct, string? search = null, int page = 1, int pageSize = 25) =>
        sessions.ListAsync(search, page, pageSize, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.Sessions, PageAction.Delete)]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken ct)
    {
        await sessions.RevokeAsync(id, ct);
        return NoContent();
    }

    [HttpPost("revoke-user/{userId:guid}"), RequirePage(PageKeys.Sessions, PageAction.Delete)]
    public async Task<RevokedSessionsDto> RevokeUser(Guid userId, CancellationToken ct) =>
        new(await sessions.RevokeUserAsync(userId, ct));

    [HttpPost("revoke-everyone"), RequirePage(PageKeys.Sessions, PageAction.Delete)]
    public async Task<RevokedSessionsDto> RevokeEveryone(CancellationToken ct) => new(await sessions.RevokeEveryoneAsync(ct));
}
