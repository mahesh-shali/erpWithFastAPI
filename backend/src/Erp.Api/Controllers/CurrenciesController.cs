using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Erp.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

/// <summary>Master › General › Currencies and their daily rates. Read also from Sales Invoices (export invoices pick them).</summary>
[ApiController]
[Route("api/currencies")]
public class CurrenciesController(ICurrencyService currencies) : ControllerBase
{
    [HttpGet, RequireAnyPage(PageKeys.Currencies, PageKeys.SalesInvoices)]
    public Task<IReadOnlyList<CurrencyDto>> List([FromQuery] bool activeOnly = false, CancellationToken ct = default) =>
        currencies.ListAsync(activeOnly, ct);

    /// <summary>The rate an invoice of that date would use: the latest on or before it.</summary>
    [HttpGet("rate"), RequireAnyPage(PageKeys.Currencies, PageKeys.SalesInvoices)]
    public Task<CurrencyRateOnDto> RateOn([FromQuery] string code, [FromQuery] DateOnly? date, CancellationToken ct) =>
        currencies.RateOnAsync(code, date, ct);

    [HttpPost, RequirePage(PageKeys.Currencies, PageAction.Write)]
    public Task<CurrencyDto> Create(UpsertCurrencyRequest req, CancellationToken ct) => currencies.CreateAsync(req, ct);

    [HttpPut("{id:guid}"), RequirePage(PageKeys.Currencies, PageAction.Update)]
    public Task<CurrencyDto> Update(Guid id, UpsertCurrencyRequest req, CancellationToken ct) => currencies.UpdateAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.Currencies, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await currencies.DeleteAsync(id, ct); return NoContent(); }

    [HttpGet("{id:guid}/rates"), RequirePage(PageKeys.Currencies)]
    public Task<IReadOnlyList<CurrencyRateDto>> Rates(Guid id, CancellationToken ct) => currencies.RatesAsync(id, ct);

    /// <summary>Enter (or correct) the rate of a date: Update right.</summary>
    [HttpPost("{id:guid}/rates"), RequirePage(PageKeys.Currencies, PageAction.Update)]
    public Task<CurrencyRateDto> SetRate(Guid id, CurrencyRateRequest req, CancellationToken ct) => currencies.SetRateAsync(id, req, ct);

    [HttpDelete("{id:guid}/rates/{rateId:guid}"), RequirePage(PageKeys.Currencies, PageAction.Delete)]
    public async Task<IActionResult> DeleteRate(Guid id, Guid rateId, CancellationToken ct)
    {
        await currencies.DeleteRateAsync(id, rateId, ct);
        return NoContent();
    }
}
