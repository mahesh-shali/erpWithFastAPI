using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Erp.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

// Before the quotation: Lead -> Customer Enquiry (+ feasibility study), and the checklist master they use.

[ApiController]
[Route("api/leads")]
public class LeadsController(ILeadService leads) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.Leads)]
    public Task<PagedResult<LeadSummaryDto>> List([FromQuery] string? status, [FromQuery] bool followUpDue = false,
        [FromQuery] string? search = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default) =>
        leads.ListAsync(status, followUpDue, search, page, pageSize, ct);

    /// <summary>Also readable from Customer Enquiries (an enquiry shows the lead it came from).</summary>
    [HttpGet("{id:guid}"), RequireAnyPage(PageKeys.Leads, PageKeys.Enquiries)]
    public Task<LeadDto> Get(Guid id, CancellationToken ct) => leads.GetAsync(id, ct);

    [HttpPost, RequirePage(PageKeys.Leads, PageAction.Write)]
    public async Task<ActionResult<LeadDto>> Create(UpsertLeadRequest req, CancellationToken ct)
    {
        var lead = await leads.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = lead.Id }, lead);
    }

    [HttpPut("{id:guid}"), RequirePage(PageKeys.Leads, PageAction.Update)]
    public Task<LeadDto> Update(Guid id, UpsertLeadRequest req, CancellationToken ct) => leads.UpdateAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.Leads, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await leads.DeleteAsync(id, ct); return NoContent(); }

    [HttpPost("{id:guid}/lost"), RequirePage(PageKeys.Leads, PageAction.Update)]
    public Task<LeadDto> Lost(Guid id, ReasonRequest req, CancellationToken ct) => leads.MarkLostAsync(id, req.Reason, ct);

    /// <summary>Creates a customer from the lead (needs Write on Customers too) or links an existing one.</summary>
    [HttpPost("{id:guid}/convert"), RequirePage(PageKeys.Leads, PageAction.Update)]
    public async Task<LeadDto> Convert(Guid id, ConvertLeadRequest req, [FromServices] IPermissionService permissions,
        [FromServices] ITenantContext tenant, CancellationToken ct)
    {
        if (req.CustomerId is null
            && !await permissions.HasAsync(tenant.UserId, tenant.OrganizationId, PageKeys.Customers, PageAction.Write, ct))
            throw new ForbiddenException("Creating a customer needs the Write right on Customers; link an existing customer instead.");
        return await leads.ConvertAsync(id, req.CustomerId, ct);
    }
}

[ApiController]
[Route("api/enquiries")]
public class EnquiriesController(IEnquiryService enquiries) : ControllerBase
{
    [HttpGet, RequirePage(PageKeys.Enquiries)]
    public Task<PagedResult<EnquirySummaryDto>> List([FromQuery] string? status, [FromQuery] string? feasibility, [FromQuery] Guid? customerId,
        [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default) =>
        enquiries.ListAsync(status, feasibility, customerId, search, page, pageSize, ct);

    /// <summary>Also readable from Quotations, which are made from an enquiry.</summary>
    [HttpGet("{id:guid}"), RequireAnyPage(PageKeys.Enquiries, PageKeys.Quotations)]
    public Task<EnquiryDto> Get(Guid id, CancellationToken ct) => enquiries.GetAsync(id, ct);

    [HttpPost, RequirePage(PageKeys.Enquiries, PageAction.Write)]
    public async Task<ActionResult<EnquiryDto>> Create(UpsertEnquiryRequest req, CancellationToken ct)
    {
        var e = await enquiries.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = e.Id }, e);
    }

    [HttpPut("{id:guid}"), RequirePage(PageKeys.Enquiries, PageAction.Update)]
    public Task<EnquiryDto> Update(Guid id, UpsertEnquiryRequest req, CancellationToken ct) => enquiries.UpdateAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.Enquiries, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await enquiries.DeleteAsync(id, ct); return NoContent(); }

    /// <summary>Records the feasibility study (checklist answers + result) on an open enquiry.</summary>
    [HttpPut("{id:guid}/feasibility"), RequirePage(PageKeys.Enquiries, PageAction.Update)]
    public Task<EnquiryDto> Feasibility(Guid id, FeasibilityRequest req, CancellationToken ct) => enquiries.RecordFeasibilityAsync(id, req, ct);

    /// <summary>We decline to quote.</summary>
    [HttpPost("{id:guid}/regret"), RequirePage(PageKeys.Enquiries, PageAction.Update)]
    public Task<EnquiryDto> Regret(Guid id, ReasonRequest req, CancellationToken ct) => enquiries.RegretAsync(id, req.Reason, ct);
}

[ApiController]
[Route("api/checklists")]
public class ChecklistsController(IChecklistService checklists) : ControllerBase
{
    /// <summary>The questions; also readable by the screens that record a checklist.</summary>
    [HttpGet, RequireAnyPage(PageKeys.Checklists, PageKeys.Enquiries, PageKeys.CustomerPos)]
    public Task<IReadOnlyList<ChecklistQuestionDto>> List([FromQuery] string? kind, [FromQuery] bool activeOnly = false,
        CancellationToken ct = default) => checklists.ListAsync(kind, activeOnly, ct);

    [HttpPost, RequirePage(PageKeys.Checklists, PageAction.Write)]
    public Task<ChecklistQuestionDto> Create(UpsertChecklistQuestionRequest req, CancellationToken ct) => checklists.CreateAsync(req, ct);

    [HttpPut("{id:guid}"), RequirePage(PageKeys.Checklists, PageAction.Update)]
    public Task<ChecklistQuestionDto> Update(Guid id, UpsertChecklistQuestionRequest req, CancellationToken ct) =>
        checklists.UpdateAsync(id, req, ct);

    [HttpDelete("{id:guid}"), RequirePage(PageKeys.Checklists, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) { await checklists.DeleteAsync(id, ct); return NoContent(); }

    [HttpPost("standard"), RequirePage(PageKeys.Checklists, PageAction.Write)]
    public Task<IReadOnlyList<ChecklistQuestionDto>> AddStandard(AddStandardChecklistRequest req, CancellationToken ct) =>
        checklists.AddStandardAsync(req.Kind, ct);
}
