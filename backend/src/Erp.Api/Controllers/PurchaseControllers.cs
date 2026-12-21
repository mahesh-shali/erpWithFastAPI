using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Controllers;

// Procure-to-pay (ROADMAP.md Phase 1). Rights like the sales documents:
// Read = list/view · Write = create · Update = edit · Delete = delete unauthorized order, cancel authorized one.
// Authorising is not a right on the order's page: it is Update on the "authorisation" page (ApprovalsController).

[ApiController]
[Route("api/purchase-orders")]
public class PurchaseOrdersController(IPurchaseOrderService pos) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.PurchaseOrders)]
    public Task<PagedResult<PurchaseOrderSummaryDto>> List([FromQuery] string? status, [FromQuery] string? approval,
        [FromQuery] Guid? vendorId, [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 25,
        CancellationToken ct = default) =>
        pos.ListAsync(status, approval, vendorId, search, page, pageSize, ct);

    /// <summary>Also readable by approvers (Planning › Authorisation) and on the GRN screen, which receives against it.</summary>
    [HttpGet("{id:guid}"), RequireAnyPage(PageKeys.PurchaseOrders, PageKeys.Authorisation, PageKeys.GoodsReceipts)]
    public Task<PurchaseOrderDto> Get(Guid id, CancellationToken ct) => pos.GetAsync(id, ct);

    [HttpPost, RequirePage(PageKeys.PurchaseOrders, PageAction.Write)]
    public async Task<ActionResult<PurchaseOrderDto>> Create(UpsertPurchaseOrderRequest req, CancellationToken ct)
    {
        var po = await pos.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = po.Id }, po);
    }

    [HttpPut("{id:guid}"), RequirePage(PageKeys.PurchaseOrders, PageAction.Update)]
    public Task<PurchaseOrderDto> Update(Guid id, UpsertPurchaseOrderRequest req, CancellationToken ct) => pos.UpdateAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.PurchaseOrders, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await pos.DeleteAsync(id, ct); return NoContent(); }

    [HttpPost("{id:guid}/cancel"), RequirePage(PageKeys.PurchaseOrders, PageAction.Delete)]
    public Task<PurchaseOrderDto> Cancel(Guid id, CancellationToken ct) => pos.CancelAsync(id, ct);

    [HttpPost("{id:guid}/short-close"), RequirePage(PageKeys.PurchaseOrders, PageAction.Update)]
    public Task<PurchaseOrderDto> ShortClose(Guid id, CancellationToken ct) => pos.ShortCloseAsync(id, ct);
}

/// <summary>Goods Received Notes. Read = list/view · Write = create · Update = edit, submit · Delete = delete draft, cancel.</summary>
[ApiController]
[Route("api/goods-receipts")]
public class GoodsReceiptsController(IGoodsReceiptService grns) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.GoodsReceipts)]
    public Task<PagedResult<GoodsReceiptSummaryDto>> List([FromQuery] string? status, [FromQuery] Guid? purchaseOrderId,
        [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default) =>
        grns.ListAsync(status, purchaseOrderId, search, page, pageSize, ct);

    [HttpGet("open-orders"), RequirePage(PageKeys.GoodsReceipts)]
    public Task<IReadOnlyList<DocumentLinkDto>> OpenOrders(CancellationToken ct) => grns.OpenOrdersAsync(ct);

    [HttpGet("{id:guid}"), RequireAnyPage(PageKeys.GoodsReceipts, PageKeys.StoreCreditNotes)]
    public Task<GoodsReceiptDto> Get(Guid id, CancellationToken ct) => grns.GetAsync(id, ct);

    [HttpPost, RequirePage(PageKeys.GoodsReceipts, PageAction.Write)]
    public async Task<ActionResult<GoodsReceiptDto>> Create(UpsertGoodsReceiptRequest req, CancellationToken ct)
    {
        var g = await grns.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = g.Id }, g);
    }

    [HttpPut("{id:guid}"), RequirePage(PageKeys.GoodsReceipts, PageAction.Update)]
    public Task<GoodsReceiptDto> Update(Guid id, UpsertGoodsReceiptRequest req, CancellationToken ct) => grns.UpdateAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.GoodsReceipts, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await grns.DeleteAsync(id, ct); return NoContent(); }

    [HttpPost("{id:guid}/submit"), RequirePage(PageKeys.GoodsReceipts, PageAction.Update)]
    public Task<GoodsReceiptDto> Submit(Guid id, CancellationToken ct) => grns.SubmitAsync(id, ct);

    [HttpPost("{id:guid}/cancel"), RequirePage(PageKeys.GoodsReceipts, PageAction.Delete)]
    public Task<GoodsReceiptDto> Cancel(Guid id, CancellationToken ct) => grns.CancelAsync(id, ct);
}

/// <summary>Inspection › Incoming Inspection: accepted / rejected quantities on submitted GRNs.</summary>
[ApiController]
[Route("api/incoming-inspections")]
public class IncomingInspectionsController(IGoodsReceiptService grns) : ControllerBase
{
    /// <summary>Submitted GRNs; <paramref name="status"/> = Pending (to inspect) or Inspected.</summary>
    [HttpGet, RequirePage(PageKeys.IncomingInspection)]
    public Task<PagedResult<GoodsReceiptSummaryDto>> List([FromQuery] string? status, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default) =>
        grns.ListAsync(DocStatus.Submitted, null, search, page, pageSize, ct, status);

    [HttpGet("{id:guid}"), RequirePage(PageKeys.IncomingInspection)]
    public Task<GoodsReceiptDto> Get(Guid id, CancellationToken ct) => grns.GetAsync(id, ct);

    [HttpPut("{id:guid}"), RequirePage(PageKeys.IncomingInspection, PageAction.Write)]
    public Task<GoodsReceiptDto> Record(Guid id, RecordInspectionRequest req, CancellationToken ct) => grns.RecordInspectionAsync(id, req, ct);
}

/// <summary>Purchase › Goods Receipt › Store Credit Notes: accepted material into stores.</summary>
[ApiController]
[Route("api/store-credit-notes")]
public class StoreCreditNotesController(IStoreCreditNoteService scns) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.StoreCreditNotes)]
    public Task<PagedResult<StoreCreditNoteSummaryDto>> List([FromQuery] string? status, [FromQuery] Guid? goodsReceiptId,
        [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default) =>
        scns.ListAsync(status, goodsReceiptId, search, page, pageSize, ct);

    [HttpGet("open-receipts"), RequirePage(PageKeys.StoreCreditNotes)]
    public Task<IReadOnlyList<CreditableReceiptDto>> OpenReceipts(CancellationToken ct) => scns.OpenReceiptsAsync(ct);

    [HttpGet("receipt-lines/{goodsReceiptId:guid}"), RequirePage(PageKeys.StoreCreditNotes)]
    public Task<IReadOnlyList<CreditableLineDto>> ReceiptLines(Guid goodsReceiptId, CancellationToken ct) =>
        scns.CreditableLinesAsync(goodsReceiptId, ct);

    [HttpGet("{id:guid}"), RequirePage(PageKeys.StoreCreditNotes)]
    public Task<StoreCreditNoteDto> Get(Guid id, CancellationToken ct) => scns.GetAsync(id, ct);

    [HttpPost, RequirePage(PageKeys.StoreCreditNotes, PageAction.Write)]
    public async Task<ActionResult<StoreCreditNoteDto>> Create(UpsertStoreCreditNoteRequest req, CancellationToken ct)
    {
        var s = await scns.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = s.Id }, s);
    }

    [HttpPut("{id:guid}"), RequirePage(PageKeys.StoreCreditNotes, PageAction.Update)]
    public Task<StoreCreditNoteDto> Update(Guid id, UpsertStoreCreditNoteRequest req, CancellationToken ct) => scns.UpdateAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.StoreCreditNotes, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await scns.DeleteAsync(id, ct); return NoContent(); }

    [HttpPost("{id:guid}/submit"), RequirePage(PageKeys.StoreCreditNotes, PageAction.Update)]
    public Task<StoreCreditNoteDto> Submit(Guid id, CancellationToken ct) => scns.SubmitAsync(id, ct);

    [HttpPost("{id:guid}/cancel"), RequirePage(PageKeys.StoreCreditNotes, PageAction.Delete)]
    public Task<StoreCreditNoteDto> Cancel(Guid id, CancellationToken ct) => scns.CancelAsync(id, ct);
}

/// <summary>Purchase & Subcontract › Bills › Purchase Bills: vendors' tax invoices against accepted GRN quantities.</summary>
[ApiController]
[Route("api/purchase-bills")]
public class PurchaseBillsController(IPurchaseBillService bills) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.PurchaseBills)]
    public Task<PagedResult<PurchaseBillSummaryDto>> List([FromQuery] string? status, [FromQuery] Guid? vendorId,
        [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default) =>
        bills.ListAsync(status, vendorId, search, page, pageSize, ct);

    [HttpGet("billable"), RequirePage(PageKeys.PurchaseBills)]
    public Task<IReadOnlyList<BillableLineDto>> Billable([FromQuery] Guid vendorId, CancellationToken ct) => bills.BillableAsync(vendorId, ct);

    [HttpGet("{id:guid}"), RequirePage(PageKeys.PurchaseBills)]
    public Task<PurchaseBillDto> Get(Guid id, CancellationToken ct) => bills.GetAsync(id, ct);

    [HttpPost, RequirePage(PageKeys.PurchaseBills, PageAction.Write)]
    public async Task<ActionResult<PurchaseBillDto>> Create(UpsertPurchaseBillRequest req, CancellationToken ct)
    {
        var b = await bills.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = b.Id }, b);
    }

    [HttpPut("{id:guid}"), RequirePage(PageKeys.PurchaseBills, PageAction.Update)]
    public Task<PurchaseBillDto> Update(Guid id, UpsertPurchaseBillRequest req, CancellationToken ct) => bills.UpdateAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.PurchaseBills, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await bills.DeleteAsync(id, ct); return NoContent(); }

    [HttpPost("{id:guid}/submit"), RequirePage(PageKeys.PurchaseBills, PageAction.Update)]
    public Task<PurchaseBillDto> Submit(Guid id, CancellationToken ct) => bills.SubmitAsync(id, ct);

    [HttpPost("{id:guid}/cancel"), RequirePage(PageKeys.PurchaseBills, PageAction.Delete)]
    public Task<PurchaseBillDto> Cancel(Guid id, CancellationToken ct) => bills.CancelAsync(id, ct);
}

/// <summary>Purchase & Subcontract › Bills › Debit Notes: rejected material returned, or a rate difference on a bill.</summary>
[ApiController]
[Route("api/debit-notes")]
public class DebitNotesController(IDebitNoteService notes) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.DebitNotes)]
    public Task<PagedResult<DebitNoteSummaryDto>> List([FromQuery] string? status, [FromQuery] string? kind, [FromQuery] Guid? vendorId,
        [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default) =>
        notes.ListAsync(status, kind, vendorId, search, page, pageSize, ct);

    /// <summary>Lines of the vendor a note can be raised on: kind = Rejection (GRN lines) or Rate Difference (bill lines).</summary>
    [HttpGet("debitable"), RequirePage(PageKeys.DebitNotes)]
    public Task<IReadOnlyList<DebitableLineDto>> Debitable([FromQuery] Guid vendorId, [FromQuery] string kind, CancellationToken ct) =>
        notes.DebitableAsync(vendorId, kind, ct);

    [HttpGet("{id:guid}"), RequirePage(PageKeys.DebitNotes)]
    public Task<DebitNoteDto> Get(Guid id, CancellationToken ct) => notes.GetAsync(id, ct);

    [HttpPost, RequirePage(PageKeys.DebitNotes, PageAction.Write)]
    public async Task<ActionResult<DebitNoteDto>> Create(UpsertDebitNoteRequest req, CancellationToken ct)
    {
        var d = await notes.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = d.Id }, d);
    }

    [HttpPut("{id:guid}"), RequirePage(PageKeys.DebitNotes, PageAction.Update)]
    public Task<DebitNoteDto> Update(Guid id, UpsertDebitNoteRequest req, CancellationToken ct) => notes.UpdateAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.DebitNotes, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await notes.DeleteAsync(id, ct); return NoContent(); }

    [HttpPost("{id:guid}/submit"), RequirePage(PageKeys.DebitNotes, PageAction.Update)]
    public Task<DebitNoteDto> Submit(Guid id, CancellationToken ct) => notes.SubmitAsync(id, ct);

    [HttpPost("{id:guid}/cancel"), RequirePage(PageKeys.DebitNotes, PageAction.Delete)]
    public Task<DebitNoteDto> Cancel(Guid id, CancellationToken ct) => notes.CancelAsync(id, ct);
}

/// <summary>Purchase › Subcontract › Subcontract Orders: Subcontract P.O.s with the material sent and the goods received back.</summary>
[ApiController]
[Route("api/subcontract-orders")]
public class SubcontractOrdersController(ISubcontractOrderService orders) : ControllerBase
{
    /// <param name="open">Only authorized, still pending orders (the ones material can be sent against).</param>
    [HttpGet, RequireAnyPage(PageKeys.SubcontractOrders, PageKeys.SubcontractChallans)]
    public Task<PagedResult<SubcontractOrderSummaryDto>> List([FromQuery] bool open, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default) =>
        orders.ListAsync(open, search, page, pageSize, ct);

    [HttpGet("{id:guid}"), RequireAnyPage(PageKeys.SubcontractOrders, PageKeys.SubcontractChallans)]
    public Task<SubcontractOrderDto> Get(Guid id, CancellationToken ct) => orders.GetAsync(id, ct);
}

/// <summary>Purchase › Subcontract › Subcontract Challans: material sent out to a subcontract vendor.</summary>
[ApiController]
[Route("api/subcontract-challans")]
public class SubcontractChallansController(ISubcontractChallanService challans) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.SubcontractChallans)]
    public Task<PagedResult<SubcontractChallanSummaryDto>> List([FromQuery] string? status, [FromQuery] Guid? purchaseOrderId,
        [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default) =>
        challans.ListAsync(status, purchaseOrderId, search, page, pageSize, ct);

    [HttpGet("{id:guid}"), RequirePage(PageKeys.SubcontractChallans)]
    public Task<SubcontractChallanDto> Get(Guid id, CancellationToken ct) => challans.GetAsync(id, ct);

    [HttpPost, RequirePage(PageKeys.SubcontractChallans, PageAction.Write)]
    public async Task<ActionResult<SubcontractChallanDto>> Create(UpsertSubcontractChallanRequest req, CancellationToken ct)
    {
        var c = await challans.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = c.Id }, c);
    }

    [HttpPut("{id:guid}"), RequirePage(PageKeys.SubcontractChallans, PageAction.Update)]
    public Task<SubcontractChallanDto> Update(Guid id, UpsertSubcontractChallanRequest req, CancellationToken ct) =>
        challans.UpdateAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.SubcontractChallans, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await challans.DeleteAsync(id, ct); return NoContent(); }

    [HttpPost("{id:guid}/submit"), RequirePage(PageKeys.SubcontractChallans, PageAction.Update)]
    public Task<SubcontractChallanDto> Submit(Guid id, CancellationToken ct) => challans.SubmitAsync(id, ct);

    [HttpPost("{id:guid}/cancel"), RequirePage(PageKeys.SubcontractChallans, PageAction.Delete)]
    public Task<SubcontractChallanDto> Cancel(Guid id, CancellationToken ct) => challans.CancelAsync(id, ct);
}

/// <summary>Planning › Authorisation: documents waiting for approval, of every type.</summary>
[ApiController]
[Route("api/approvals")]
public class ApprovalsController(IApprovalService approvals) : ControllerBase
{
    [HttpGet("types"), RequirePage(PageKeys.Authorisation)]
    public Task<IReadOnlyList<ApprovalTypeDto>> Types(CancellationToken ct) => approvals.TypesAsync(ct);

    [HttpGet("pending"), RequirePage(PageKeys.Authorisation)]
    public Task<IReadOnlyList<PendingApprovalDto>> Pending([FromQuery] string? type, CancellationToken ct) => approvals.PendingAsync(type, ct);

    [HttpPost("{type}/{id:guid}/approve"), RequirePage(PageKeys.Authorisation, PageAction.Update)]
    public Task<ApprovalResultDto> Approve(string type, Guid id, CancellationToken ct) => approvals.ApproveAsync(type, id, ct);

    [HttpPost("{type}/{id:guid}/reject"), RequirePage(PageKeys.Authorisation, PageAction.Update)]
    public Task<ApprovalResultDto> Reject(string type, Guid id, RejectRequest req, CancellationToken ct) =>
        approvals.RejectAsync(type, id, req.Reason, ct);
}

[ApiController]
[Route("api/purchase/lookups")]
public class PurchaseLookupsController(ErpDbContext db) : ControllerBase
{
    /// <summary>Vendors for the order form's picker (name, state for the GST split, GSTIN, payment terms).</summary>
    [HttpGet("vendors"), RequireAnyPage(PageKeys.PurchaseOrders, PageKeys.Vendors, PageKeys.PurchaseBills, PageKeys.DebitNotes, PageKeys.Payments,
        PageKeys.ExpenseBills)]
    public async Task<IReadOnlyList<VendorDto>> Vendors(CancellationToken ct) =>
        await db.Vendors.AsNoTracking().OrderBy(v => v.Name).Take(1000)
            .Select(v => new VendorDto(v.Id, v.Name, v.ContactPerson, v.Email, v.Phone, v.TaxId, v.Pan, v.Address, v.City, v.State,
                v.PostalCode, v.Country, v.PaymentTermsDays, null, null, null, null)) // bank details are not needed on an order
            .ToListAsync(ct);
}
