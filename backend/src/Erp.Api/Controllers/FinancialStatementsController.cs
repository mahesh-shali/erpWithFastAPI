using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

/// <summary>Accounts › Financial Statements. Read-only and part of every plan, like the General Ledger.</summary>
[ApiController]
[Route("api/financial-statements")]
public class FinancialStatementsController(IFinancialStatementService statements) : ControllerBase
{
    [HttpGet("profit-and-loss"), RequirePage(PageKeys.ProfitAndLoss)]
    public Task<ProfitAndLossDto> ProfitAndLoss([FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) => statements.ProfitAndLossAsync(from, to, ct);

    [HttpGet("balance-sheet"), RequirePage(PageKeys.BalanceSheet)]
    public Task<BalanceSheetDto> BalanceSheet([FromQuery] DateOnly date, CancellationToken ct) => statements.BalanceSheetAsync(date, ct);
}
