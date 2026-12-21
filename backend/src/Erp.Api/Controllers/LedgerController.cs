using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

/// <summary>Accounts › General Ledger. Read-only and part of every plan: it shows documents the organization already has.</summary>
[ApiController]
[Route("api/ledger")]
public class LedgerController(IGeneralLedgerService ledger) : ControllerBase
{
    /// <summary>The trial balance: every ledger with a balance or an entry. Both dates in one financial year.</summary>
    [HttpGet, RequirePage(PageKeys.Ledger)]
    public Task<TrialBalanceDto> Get([FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) => ledger.TrialBalanceAsync(from, to, ct);

    [HttpGet("statement"), RequirePage(PageKeys.Ledger)]
    public Task<LedgerStatementDto> Statement([FromQuery] string key, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        ledger.StatementAsync(key, from, to, ct);
}
