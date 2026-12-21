using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Erp.Api.Controllers;

// Accounts (ROADMAP.md Phase 6). Recording needs the plan feature "bank-transactions" (402 without). Reading, cancelling and
// ticking off don't: an organization whose plan ended keeps its books, and a receipt can't block an invoice for good.

/// <summary>402 unless the organization's plan includes the feature. Runs after the page right was checked.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RequireFeatureAttribute(string feature) : Attribute, IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var http = context.HttpContext;
        await http.RequestServices.GetRequiredService<IBillingService>().EnsureAsync(feature, http.RequestAborted);
        await next();
    }
}

/// <summary>Accounts › Banking › Bank Accounts.</summary>
[ApiController]
[Route("api/bank-accounts")]
public class BankAccountsController(IBankingService banking, IBillingService billing) : ControllerBase
{
    private async Task<bool> CanRecordAsync(CancellationToken ct) => (await billing.UnlockedAsync(ct)).Contains(PlanFeature.BankTransactions);

    [HttpGet, RequirePage(PageKeys.BankAccounts)]
    public async Task<BankAccountsDto> List(CancellationToken ct) => new(await CanRecordAsync(ct), await banking.AccountsAsync(ct));

    /// <summary>Names only, for the pickers of the screens that record money.</summary>
    [HttpGet("lookup"), RequireAnyPage(PageKeys.BankAccounts, PageKeys.BankTransactions, PageKeys.Receipts, PageKeys.Payments, PageKeys.ExpenseBills)]
    public async Task<BankAccountLookupsDto> Lookup(CancellationToken ct) => new(await CanRecordAsync(ct), await banking.AccountLookupAsync(ct));

    [HttpPost, RequirePage(PageKeys.BankAccounts, PageAction.Write), RequireFeature(PlanFeature.BankTransactions)]
    public Task<BankAccountDto> Create(UpsertBankAccountRequest req, CancellationToken ct) => banking.SaveAccountAsync(null, req, ct);

    [HttpPut("{id:guid}"), RequirePage(PageKeys.BankAccounts, PageAction.Update), RequireFeature(PlanFeature.BankTransactions)]
    public Task<BankAccountDto> Update(Guid id, UpsertBankAccountRequest req, CancellationToken ct) => banking.SaveAccountAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.BankAccounts, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await banking.DeleteAccountAsync(id, ct); return NoContent(); }
}

/// <summary>Accounts › Receipts: money from customers (against invoices or in advance) and other income.</summary>
[ApiController]
[Route("api/receipts")]
public class ReceiptsController(IBankingService banking) : ControllerBase
{
    private const string Kind = BankTransactionKind.Receipt;

    /// <param name="advances">Only receipts with money not yet set against an invoice.</param>
    [HttpGet, RequirePage(PageKeys.Receipts)]
    public Task<PagedResult<MoneySummaryDto>> List([FromQuery] string? status, [FromQuery] Guid? partyId, [FromQuery] bool advances, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default) =>
        banking.ListAsync(Kind, status, partyId, advances, search, page, pageSize, ct);

    /// <summary>Issued invoices with money still to come, the oldest due date first.</summary>
    [HttpGet("open"), RequirePage(PageKeys.Receipts)]
    public Task<IReadOnlyList<OpenItemDto>> Open([FromQuery] Guid? partyId, CancellationToken ct) => banking.OpenItemsAsync(Kind, partyId, ct);

    [HttpGet("settlement/{documentKind}/{documentId:guid}"), RequirePage(PageKeys.Receipts)]
    public Task<SettlementDto> Settlement(string documentKind, Guid documentId, CancellationToken ct) => banking.SettlementAsync(Kind, documentKind, documentId, ct);

    [HttpGet("{id:guid}"), RequirePage(PageKeys.Receipts)]
    public Task<MoneyDto> Get(Guid id, CancellationToken ct) => banking.GetAsync(Kind, id, ct);

    [HttpPost, RequirePage(PageKeys.Receipts, PageAction.Write), RequireFeature(PlanFeature.BankTransactions)]
    public async Task<ActionResult<MoneyDto>> Create(RecordMoneyRequest req, CancellationToken ct)
    {
        var m = await banking.RecordAsync(Kind, req, ct);
        return CreatedAtAction(nameof(Get), new { id = m.Id }, m);
    }

    [HttpPut("{id:guid}/allocations"), RequirePage(PageKeys.Receipts, PageAction.Update), RequireFeature(PlanFeature.BankTransactions)]
    public Task<MoneyDto> Allocate(Guid id, AllocateRequest req, CancellationToken ct) => banking.AllocateAsync(Kind, id, req, ct);

    [HttpPost("{id:guid}/cancel"), RequirePage(PageKeys.Receipts, PageAction.Delete)]
    public async Task<MoneyDto> Cancel(Guid id, CancellationToken ct) { await banking.CancelAsync(Kind, id, ct); return await banking.GetAsync(Kind, id, ct); }
}

/// <summary>Accounts › Payments: paying vendors' bills (or in advance) and direct expenses.</summary>
[ApiController]
[Route("api/payments")]
public class PaymentsController(IBankingService banking) : ControllerBase
{
    private const string Kind = BankTransactionKind.Payment;

    [HttpGet, RequirePage(PageKeys.Payments)]
    public Task<PagedResult<MoneySummaryDto>> List([FromQuery] string? status, [FromQuery] Guid? partyId, [FromQuery] bool advances, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default) =>
        banking.ListAsync(Kind, status, partyId, advances, search, page, pageSize, ct);

    /// <summary>Purchase and expense bills still to pay, the oldest due date first.</summary>
    [HttpGet("open"), RequirePage(PageKeys.Payments)]
    public Task<IReadOnlyList<OpenItemDto>> Open([FromQuery] Guid? partyId, CancellationToken ct) => banking.OpenItemsAsync(Kind, partyId, ct);

    [HttpGet("settlement/{documentKind}/{documentId:guid}"), RequirePage(PageKeys.Payments)]
    public Task<SettlementDto> Settlement(string documentKind, Guid documentId, CancellationToken ct) => banking.SettlementAsync(Kind, documentKind, documentId, ct);

    [HttpGet("{id:guid}"), RequirePage(PageKeys.Payments)]
    public Task<MoneyDto> Get(Guid id, CancellationToken ct) => banking.GetAsync(Kind, id, ct);

    [HttpPost, RequirePage(PageKeys.Payments, PageAction.Write), RequireFeature(PlanFeature.BankTransactions)]
    public async Task<ActionResult<MoneyDto>> Create(RecordMoneyRequest req, CancellationToken ct)
    {
        var m = await banking.RecordAsync(Kind, req, ct);
        return CreatedAtAction(nameof(Get), new { id = m.Id }, m);
    }

    [HttpPut("{id:guid}/allocations"), RequirePage(PageKeys.Payments, PageAction.Update), RequireFeature(PlanFeature.BankTransactions)]
    public Task<MoneyDto> Allocate(Guid id, AllocateRequest req, CancellationToken ct) => banking.AllocateAsync(Kind, id, req, ct);

    [HttpPost("{id:guid}/cancel"), RequirePage(PageKeys.Payments, PageAction.Delete)]
    public async Task<MoneyDto> Cancel(Guid id, CancellationToken ct) { await banking.CancelAsync(Kind, id, ct); return await banking.GetAsync(Kind, id, ct); }
}

/// <summary>Accounts › Banking › Bank Transactions: an account's statement, transfers, and ticking off against the bank.</summary>
[ApiController]
[Route("api/bank-transactions")]
public class BankTransactionsController(IBankingService banking) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.BankTransactions)]
    public Task<BankStatementDto> Statement([FromQuery] Guid accountId, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        banking.StatementAsync(accountId, from, to, ct);

    [HttpPost("transfers"), RequirePage(PageKeys.BankTransactions, PageAction.Write), RequireFeature(PlanFeature.BankTransactions)]
    public async Task<IActionResult> Transfer(TransferRequest req, CancellationToken ct) => Ok(new { id = await banking.TransferAsync(req, ct) });

    [HttpPost("transfers/{id:guid}/cancel"), RequirePage(PageKeys.BankTransactions, PageAction.Delete)]
    public async Task<IActionResult> CancelTransfer(Guid id, CancellationToken ct) { await banking.CancelAsync(BankTransactionKind.Transfer, id, ct); return NoContent(); }

    [HttpPut("{id:guid}/cleared"), RequirePage(PageKeys.BankTransactions, PageAction.Update)]
    public async Task<IActionResult> Clear(Guid id, ClearRequest req, CancellationToken ct) { await banking.ClearAsync(id, req, ct); return NoContent(); }
}

/// <summary>Accounts › Payments › Expense Bills: vendors' bills for services and expenses, without a P.O. or goods.</summary>
[ApiController]
[Route("api/expense-bills")]
public class ExpenseBillsController(IExpenseBillService bills) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.ExpenseBills)]
    public Task<PagedResult<ExpenseBillSummaryDto>> List([FromQuery] string? status, [FromQuery] Guid? vendorId, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default) => bills.ListAsync(status, vendorId, search, page, pageSize, ct);

    [HttpGet("{id:guid}"), RequirePage(PageKeys.ExpenseBills)]
    public Task<ExpenseBillDto> Get(Guid id, CancellationToken ct) => bills.GetAsync(id, ct);

    [HttpPost, RequirePage(PageKeys.ExpenseBills, PageAction.Write), RequireFeature(PlanFeature.BankTransactions)]
    public async Task<ActionResult<ExpenseBillDto>> Create(CreateExpenseBillRequest req, CancellationToken ct)
    {
        var b = await bills.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = b.Id }, b);
    }

    [HttpPost("{id:guid}/cancel"), RequirePage(PageKeys.ExpenseBills, PageAction.Delete)]
    public Task<ExpenseBillDto> Cancel(Guid id, CancellationToken ct) => bills.CancelAsync(id, ct);
}
