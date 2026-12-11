using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface ILeadService
{
    Task<PagedResult<LeadSummaryDto>> ListAsync(string? status, bool followUpDue, string? search, int page, int pageSize, CancellationToken ct);
    Task<LeadDto> GetAsync(Guid id, CancellationToken ct);
    Task<LeadDto> CreateAsync(UpsertLeadRequest req, CancellationToken ct);
    Task<LeadDto> UpdateAsync(Guid id, UpsertLeadRequest req, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<LeadDto> MarkLostAsync(Guid id, string reason, CancellationToken ct);
    Task<LeadDto> ConvertAsync(Guid id, Guid? customerId, CancellationToken ct);
}

/// <summary>
/// Leads (ROADMAP.md Phase 2): New → Contacted → Qualified (set by editing) → Converted (a customer created from it or an
/// existing one linked; enquiries can then be raised) or Lost (reason). Converted and lost leads are read-only.
/// </summary>
public sealed class LeadService(ErpDbContext db, IStockPosting posting, ITenantContext tenant, TimeProvider clock) : ILeadService
{
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<PagedResult<LeadSummaryDto>> ListAsync(string? status, bool followUpDue, string? search, int page, int pageSize,
        CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var today = Today;
        var q = db.Leads.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
        if (followUpDue) q = q.Where(x => LeadStatus.Editable.Contains(x.Status) && x.NextFollowUp != null && x.NextFollowUp <= today);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = $"%{search.Trim()}%";
            q = q.Where(x => EF.Functions.ILike(x.Number, like) || EF.Functions.ILike(x.CompanyName, like)
                             || (x.ContactName != null && EF.Functions.ILike(x.ContactName, like))
                             || (x.Phone != null && EF.Functions.ILike(x.Phone, like)));
        }
        var total = await q.LongCountAsync(ct);
        var items = await q.OrderByDescending(x => x.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new LeadSummaryDto(x.Id, x.Number, x.CompanyName, x.ContactName, x.Phone, x.Source, x.NextFollowUp,
                LeadStatus.Editable.Contains(x.Status) && x.NextFollowUp != null && x.NextFollowUp <= today, x.Status, x.CreatedAt))
            .ToListAsync(ct);
        return new PagedResult<LeadSummaryDto>(items, page, pageSize, total);
    }

    public async Task<LeadDto> GetAsync(Guid id, CancellationToken ct)
    {
        var x = await db.Leads.AsNoTracking().Include(l => l.Customer).FirstOrDefaultAsync(l => l.Id == id, ct)
                ?? throw new NotFoundException("Lead not found.");
        var createdBy = await db.Users.AsNoTracking().Where(u => u.Id == x.CreatedByUserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        var enquiries = await db.CustomerEnquiries.AsNoTracking().Where(e => e.LeadId == id).OrderBy(e => e.CreatedAt)
            .Select(e => new DocumentLinkDto(e.Id, e.Number, e.Status, e.EnquiryDate, 0, e.CustomerRef)).ToListAsync(ct);
        return new LeadDto(x.Id, x.Number, x.CompanyName, x.ContactName, x.Phone, x.Email, x.City, x.State, x.Source, x.Requirement,
            x.NextFollowUp, x.Status, x.LostReason, x.CustomerId, x.Customer?.Name, createdBy, x.CreatedAt, x.ClosedAt, enquiries);
    }

    public async Task<LeadDto> CreateAsync(UpsertLeadRequest req, CancellationToken ct)
    {
        Validate(req);
        var id = await db.InTransactionAsync(async () =>
        {
            var x = new Lead { Id = Guid.NewGuid(), Number = await posting.NextFyNumberAsync("LD", Today, ct), CreatedByUserId = tenant.UserId };
            Apply(x, req);
            db.Leads.Add(x);
            await db.SaveChangesAsync(ct);
            return x.Id;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<LeadDto> UpdateAsync(Guid id, UpsertLeadRequest req, CancellationToken ct)
    {
        Validate(req);
        await db.InTransactionAsync(async () =>
        {
            var x = await db.LockAsync<Lead>("leads", id, "Lead not found.", ct);
            EnsureOpen(x, "edited");
            Apply(x, req);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct) =>
        await db.InTransactionAsync(async () =>
        {
            var x = await db.LockAsync<Lead>("leads", id, "Lead not found.", ct);
            if (x.Status == LeadStatus.Converted) throw new DomainException("A converted lead can't be deleted.");
            if (await db.CustomerEnquiries.AnyAsync(e => e.LeadId == id, ct)) throw new DomainException("This lead has enquiries and can't be deleted.");
            db.Leads.Remove(x);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    public async Task<LeadDto> MarkLostAsync(Guid id, string reason, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var x = await db.LockAsync<Lead>("leads", id, "Lead not found.", ct);
            EnsureOpen(x, "marked lost");
            x.Status = LeadStatus.Lost;
            x.LostReason = reason.Trim();
            x.ClosedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<LeadDto> ConvertAsync(Guid id, Guid? customerId, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var x = await db.LockAsync<Lead>("leads", id, "Lead not found.", ct);
            EnsureOpen(x, "converted");
            if (customerId is { } cid)
            {
                if (!await db.Customers.AnyAsync(c => c.Id == cid, ct)) throw new NotFoundException("Customer not found.");
                x.CustomerId = cid;
            }
            else
            {
                if (await db.Customers.AnyAsync(c => c.Name.ToLower() == x.CompanyName.ToLower(), ct))
                    throw new DomainException($"A customer named {x.CompanyName} already exists; link the lead to it instead.");
                var c = new Customer
                {
                    Id = Guid.NewGuid(), Name = x.CompanyName, ContactPerson = x.ContactName, Phone = x.Phone, Email = x.Email, City = x.City,
                    State = x.State, Country = "India",
                };
                db.Customers.Add(c);
                x.CustomerId = c.Id;
            }
            x.Status = LeadStatus.Converted;
            x.ClosedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    private static void EnsureOpen(Lead x, string verb)
    {
        if (!LeadStatus.Editable.Contains(x.Status)) throw new DomainException($"A {x.Status.ToLowerInvariant()} lead can't be {verb}.");
    }

    private static void Validate(UpsertLeadRequest req)
    {
        if (req.Status is { Length: > 0 } s && !LeadStatus.Editable.Contains(s))
            throw new DomainException("Status must be New, Contacted or Qualified (use Convert or Mark lost for the others).");
    }

    private static void Apply(Lead x, UpsertLeadRequest req)
    {
        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        x.CompanyName = req.CompanyName.Trim();
        x.ContactName = Clean(req.ContactName);
        x.Phone = Clean(req.Phone);
        x.Email = Clean(req.Email);
        x.City = Clean(req.City);
        x.State = Clean(req.State);
        x.Source = Clean(req.Source);
        x.Requirement = Clean(req.Requirement);
        x.NextFollowUp = req.NextFollowUp;
        x.Status = string.IsNullOrWhiteSpace(req.Status) ? x.Status : req.Status;
    }
}

public interface IEnquiryService
{
    Task<PagedResult<EnquirySummaryDto>> ListAsync(string? status, string? feasibility, Guid? customerId, string? search, int page,
        int pageSize, CancellationToken ct);
    Task<EnquiryDto> GetAsync(Guid id, CancellationToken ct);
    Task<EnquiryDto> CreateAsync(UpsertEnquiryRequest req, CancellationToken ct);
    Task<EnquiryDto> UpdateAsync(Guid id, UpsertEnquiryRequest req, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<EnquiryDto> RecordFeasibilityAsync(Guid id, FeasibilityRequest req, CancellationToken ct);
    Task<EnquiryDto> RegretAsync(Guid id, string reason, CancellationToken ct);
}

/// <summary>
/// Customer Enquiry (ROADMAP.md Phase 2): Open → Quoted (a quotation made from it, <see cref="QuotationService"/> under this
/// row's lock) or Regretted (we decline). The feasibility study (checklist answers + Feasible / Not Feasible) is recorded on
/// an open enquiry; changing the lines afterwards sends it back to Pending. Only a feasible enquiry can be quoted.
/// </summary>
public sealed class EnquiryService(ErpDbContext db, IStockPosting posting, ITenantContext tenant, TimeProvider clock) : IEnquiryService
{
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<PagedResult<EnquirySummaryDto>> ListAsync(string? status, string? feasibility, Guid? customerId, string? search,
        int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.CustomerEnquiries.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
        if (!string.IsNullOrWhiteSpace(feasibility)) q = q.Where(x => x.Feasibility == feasibility);
        if (customerId is not null) q = q.Where(x => x.CustomerId == customerId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = $"%{search.Trim()}%";
            q = q.Where(x => EF.Functions.ILike(x.Number, like) || EF.Functions.ILike(x.Customer!.Name, like)
                             || (x.CustomerRef != null && EF.Functions.ILike(x.CustomerRef, like)));
        }
        var total = await q.LongCountAsync(ct);
        var items = await q.OrderByDescending(x => x.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new EnquirySummaryDto(x.Id, x.Number, x.Customer!.Name, x.EnquiryDate, x.CustomerRef, x.RequiredBy, x.Status,
                x.Feasibility, x.Lines.Count, x.CreatedAt))
            .ToListAsync(ct);
        return new PagedResult<EnquirySummaryDto>(items, page, pageSize, total);
    }

    public async Task<EnquiryDto> GetAsync(Guid id, CancellationToken ct)
    {
        var x = await db.CustomerEnquiries.AsNoTracking().Include(e => e.Customer).Include(e => e.Lead)
            .Include(e => e.Lines.OrderBy(l => l.LineNo)).ThenInclude(l => l.Product!).ThenInclude(p => p.Uom)
            .AsSplitQuery().FirstOrDefaultAsync(e => e.Id == id, ct) ?? throw new NotFoundException("Enquiry not found.");
        var userIds = new[] { x.CreatedByUserId, x.FeasibilityByUserId ?? Guid.Empty };
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var answers = await db.ChecklistAnswers.AsNoTracking()
            .Where(a => a.Kind == ChecklistKind.Feasibility && a.DocumentId == id).OrderBy(a => a.LineNo)
            .Select(a => new ChecklistAnswerDto(a.LineNo, a.QuestionId, a.Question, a.Answer, a.Remarks)).ToListAsync(ct);
        var quotations = await db.SalesQuotations.AsNoTracking().Where(q => q.EnquiryId == id).OrderBy(q => q.CreatedAt)
            .Select(q => new DocumentLinkDto(q.Id, q.Number, q.Status, q.QuoteDate, q.GrandTotal, q.ApprovalStatus)).ToListAsync(ct);
        return new EnquiryDto(x.Id, x.Number, x.CustomerId, x.Customer!.Name, x.LeadId, x.Lead?.Number, x.EnquiryDate, x.CustomerRef,
            x.RequiredBy, x.Remarks, x.Status, x.RegretReason, x.Feasibility, x.FeasibilityRemarks,
            x.FeasibilityByUserId is { } f ? names.GetValueOrDefault(f) : null, x.FeasibilityAt, names.GetValueOrDefault(x.CreatedByUserId),
            x.CreatedAt, x.ClosedAt,
            x.Lines.OrderBy(l => l.LineNo).Select(l => new EnquiryLineDto(l.Id, l.LineNo, l.ProductId, l.Product?.Sku, l.Product?.Name,
                l.Product?.Uom?.Code, l.Description, l.Quantity, l.TargetRate)).ToList(),
            answers, quotations);
    }

    public async Task<EnquiryDto> CreateAsync(UpsertEnquiryRequest req, CancellationToken ct)
    {
        await ValidateAsync(req, ct);
        var date = req.EnquiryDate ?? Today;
        var id = await db.InTransactionAsync(async () =>
        {
            var x = new CustomerEnquiry
            {
                Id = Guid.NewGuid(), Number = await posting.NextFyNumberAsync("EN", date, ct), CreatedByUserId = tenant.UserId,
            };
            Apply(x, req);
            db.CustomerEnquiries.Add(x);
            await db.SaveChangesAsync(ct);
            return x.Id;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<EnquiryDto> UpdateAsync(Guid id, UpsertEnquiryRequest req, CancellationToken ct)
    {
        await ValidateAsync(req, ct);
        await db.InTransactionAsync(async () =>
        {
            var x = await db.LockAsync<CustomerEnquiry>("customer_enquiries", id, "Enquiry not found.", ct);
            EnsureOpen(x, "edited");
            if (FinancialYear.StartYear(req.EnquiryDate ?? Today) != FinancialYear.StartYear(x.EnquiryDate))
                throw new DomainException($"The date must stay in financial year {FinancialYear.Label(x.EnquiryDate)} (the number's year).");
            var before = await db.CustomerEnquiryLines.AsNoTracking().Where(l => l.CustomerEnquiryId == id).OrderBy(l => l.LineNo)
                .Select(l => new { l.ProductId, l.Description, l.Quantity }).ToListAsync(ct);
            await db.CustomerEnquiryLines.Where(l => l.CustomerEnquiryId == id).ExecuteDeleteAsync(ct);
            Apply(x, req);
            foreach (var line in x.Lines) { line.CustomerEnquiryId = id; db.CustomerEnquiryLines.Add(line); }
            // The study was made for the old requirement: what is asked changed, so it has to be made again.
            var after = x.Lines.Select(l => new { l.ProductId, l.Description, l.Quantity }).ToList();
            if (x.CustomerId != req.CustomerId || !before.SequenceEqual(after)) ResetFeasibility(x);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct) =>
        await db.InTransactionAsync(async () =>
        {
            var x = await db.LockAsync<CustomerEnquiry>("customer_enquiries", id, "Enquiry not found.", ct);
            EnsureOpen(x, "deleted");
            if (await db.SalesQuotations.AnyAsync(q => q.EnquiryId == id, ct)) throw new DomainException("This enquiry has quotations.");
            await db.ChecklistAnswers.Where(a => a.Kind == ChecklistKind.Feasibility && a.DocumentId == id).ExecuteDeleteAsync(ct);
            db.CustomerEnquiries.Remove(x);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    public async Task<EnquiryDto> RecordFeasibilityAsync(Guid id, FeasibilityRequest req, CancellationToken ct)
    {
        if (req.Result != FeasibilityResult.Feasible && req.Result != FeasibilityResult.NotFeasible)
            throw new DomainException("The result must be Feasible or Not Feasible.");
        if (req.Result == FeasibilityResult.NotFeasible && string.IsNullOrWhiteSpace(req.Remarks))
            throw new DomainException("Say why it is not feasible.");
        var answers = Checklists.Validate(req.Answers);
        await db.InTransactionAsync(async () =>
        {
            var x = await db.LockAsync<CustomerEnquiry>("customer_enquiries", id, "Enquiry not found.", ct);
            EnsureOpen(x, "studied");
            await Checklists.ReplaceAsync(db, ChecklistKind.Feasibility, id, answers, ct);
            x.Feasibility = req.Result;
            x.FeasibilityRemarks = string.IsNullOrWhiteSpace(req.Remarks) ? null : req.Remarks.Trim();
            x.FeasibilityByUserId = tenant.UserId;
            x.FeasibilityAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<EnquiryDto> RegretAsync(Guid id, string reason, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var x = await db.LockAsync<CustomerEnquiry>("customer_enquiries", id, "Enquiry not found.", ct);
            EnsureOpen(x, "regretted");
            x.Status = EnquiryStatus.Regretted;
            x.RegretReason = reason.Trim();
            x.ClosedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    private static void ResetFeasibility(CustomerEnquiry x)
    {
        x.Feasibility = FeasibilityResult.Pending;
        x.FeasibilityByUserId = null;
        x.FeasibilityAt = null;
    }

    private static void EnsureOpen(CustomerEnquiry x, string verb)
    {
        if (x.Status != EnquiryStatus.Open) throw new DomainException($"A {x.Status.ToLowerInvariant()} enquiry can't be {verb}.");
    }

    private void Apply(CustomerEnquiry x, UpsertEnquiryRequest req)
    {
        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        x.CustomerId = req.CustomerId;
        x.LeadId = req.LeadId;
        x.EnquiryDate = req.EnquiryDate ?? Today;
        x.CustomerRef = Clean(req.CustomerRef);
        x.RequiredBy = req.RequiredBy;
        x.Remarks = Clean(req.Remarks);
        x.Lines = req.Lines.Select((l, i) => new CustomerEnquiryLine
        {
            LineNo = i + 1, ProductId = l.ProductId, Description = Clean(l.Description), Quantity = l.Quantity, TargetRate = l.TargetRate,
        }).ToList();
    }

    private async Task ValidateAsync(UpsertEnquiryRequest req, CancellationToken ct)
    {
        if (req.Lines.Count == 0) throw new DomainException("Add at least one item.");
        if (req.Lines.Any(l => l.ProductId is null && string.IsNullOrWhiteSpace(l.Description)))
            throw new DomainException("Choose an item or describe it on every line.");
        if (req.Lines.Where(l => l.ProductId is not null).GroupBy(l => l.ProductId).Any(g => g.Count() > 1))
            throw new DomainException("Each item can appear only once.");
        var date = req.EnquiryDate ?? Today;
        if (date > Today) throw new DomainException("The enquiry date can't be in the future.");
        if (req.RequiredBy is { } r && r < date) throw new DomainException("Required by can't be before the enquiry date.");
        if (!await db.Customers.AnyAsync(c => c.Id == req.CustomerId, ct)) throw new NotFoundException("Customer not found.");
        if (req.LeadId is { } leadId)
        {
            var lead = await db.Leads.AsNoTracking().FirstOrDefaultAsync(l => l.Id == leadId, ct) ?? throw new NotFoundException("Lead not found.");
            if (lead.CustomerId != req.CustomerId) throw new DomainException($"Lead {lead.Number} isn't converted to this customer.");
        }
        var ids = req.Lines.Where(l => l.ProductId is not null).Select(l => l.ProductId!.Value).ToList();
        var products = await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id)).ToListAsync(ct);
        if (products.Count != ids.Count) throw new NotFoundException("One or more items not found.");
        if (products.FirstOrDefault(p => !p.IsActive) is { } inactive) throw new DomainException($"Item {inactive.Sku} is inactive.");
    }
}

public interface IChecklistService
{
    Task<IReadOnlyList<ChecklistQuestionDto>> ListAsync(string? kind, bool activeOnly, CancellationToken ct);
    Task<ChecklistQuestionDto> CreateAsync(UpsertChecklistQuestionRequest req, CancellationToken ct);
    Task<ChecklistQuestionDto> UpdateAsync(Guid id, UpsertChecklistQuestionRequest req, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    /// <summary>Adds the standard questions of a kind that has none yet.</summary>
    Task<IReadOnlyList<ChecklistQuestionDto>> AddStandardAsync(string kind, CancellationToken ct);
}

/// <summary>Master › General › Checklists, and the helpers documents use to record answers against them.</summary>
public sealed class Checklists(ErpDbContext db) : IChecklistService
{
    public static readonly IReadOnlyDictionary<string, string[]> Standard = new Dictionary<string, string[]>
    {
        [ChecklistKind.Feasibility] =
        [
            "Drawing / specification received and clear",
            "Material is available or can be procured in time",
            "Process and machines are available in house (or through subcontract)",
            "Required tolerances and finish can be achieved",
            "Inspection and testing facilities are available",
            "The required delivery date can be met",
            "Special packing or statutory requirements can be met",
        ],
        [ChecklistKind.ContractReview] =
        [
            "Order quantity, rate and item match our quotation",
            "Drawing revision on the order is the one we quoted against",
            "Delivery schedule is acceptable",
            "Payment terms are acceptable",
            "Taxes, freight and packing terms are clear",
            "Quality / inspection requirements are understood",
            "Any deviation from the quotation is agreed in writing",
        ],
        [ChecklistKind.RiskAnalysis] =
        [
            "Customer credit risk (payment history, outstanding)",
            "Material price or availability risk",
            "Capacity risk (machine / manpower load)",
            "Technical risk (new process, tight tolerances)",
            "Subcontractor dependency risk",
            "Delivery penalty / liquidated damages risk",
        ],
    };

    public async Task<IReadOnlyList<ChecklistQuestionDto>> ListAsync(string? kind, bool activeOnly, CancellationToken ct)
    {
        var q = db.ChecklistQuestions.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(kind)) q = q.Where(x => x.Kind == kind);
        if (activeOnly) q = q.Where(x => x.IsActive);
        return await q.OrderBy(x => x.Kind).ThenBy(x => x.SortOrder).ThenBy(x => x.CreatedAt)
            .Select(x => new ChecklistQuestionDto(x.Id, x.Kind, x.Question, x.SortOrder, x.IsActive)).ToListAsync(ct);
    }

    public async Task<ChecklistQuestionDto> CreateAsync(UpsertChecklistQuestionRequest req, CancellationToken ct)
    {
        EnsureKind(req.Kind);
        var x = new ChecklistQuestion { Kind = req.Kind, Question = req.Question.Trim(), SortOrder = req.SortOrder, IsActive = req.IsActive };
        db.ChecklistQuestions.Add(x);
        await db.SaveChangesAsync(ct);
        return new ChecklistQuestionDto(x.Id, x.Kind, x.Question, x.SortOrder, x.IsActive);
    }

    public async Task<ChecklistQuestionDto> UpdateAsync(Guid id, UpsertChecklistQuestionRequest req, CancellationToken ct)
    {
        EnsureKind(req.Kind);
        var x = await db.ChecklistQuestions.FirstOrDefaultAsync(q => q.Id == id, ct) ?? throw new NotFoundException("Question not found.");
        if (x.Kind != req.Kind) throw new DomainException("A question can't move to another checklist.");
        x.Question = req.Question.Trim();
        x.SortOrder = req.SortOrder;
        x.IsActive = req.IsActive;
        await db.SaveChangesAsync(ct);
        return new ChecklistQuestionDto(x.Id, x.Kind, x.Question, x.SortOrder, x.IsActive);
    }

    /// <summary>Answers keep the question text, so deleting a question never changes a recorded checklist.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var x = await db.ChecklistQuestions.FirstOrDefaultAsync(q => q.Id == id, ct) ?? throw new NotFoundException("Question not found.");
        db.ChecklistQuestions.Remove(x);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<ChecklistQuestionDto>> AddStandardAsync(string kind, CancellationToken ct)
    {
        EnsureKind(kind);
        if (await db.ChecklistQuestions.AnyAsync(q => q.Kind == kind, ct))
            throw new DomainException($"The {kind} checklist already has questions.");
        var i = 0;
        foreach (var text in Standard[kind]) db.ChecklistQuestions.Add(new ChecklistQuestion { Kind = kind, Question = text, SortOrder = ++i * 10, IsActive = true });
        await db.SaveChangesAsync(ct);
        return await ListAsync(kind, false, ct);
    }

    private static void EnsureKind(string kind)
    {
        if (!ChecklistKind.All.Contains(kind)) throw new DomainException($"Unknown checklist: {kind}.");
    }

    /// <summary>Checks a set of answers (at least one; Yes / No / N/A; a remark for every No).</summary>
    public static IReadOnlyList<ChecklistAnswerRequest> Validate(IReadOnlyList<ChecklistAnswerRequest> answers)
    {
        if (answers.Count == 0) throw new DomainException("Answer at least one question (add questions in Master › General › Checklists).");
        if (answers.FirstOrDefault(a => !ChecklistAnswerValue.All.Contains(a.Answer)) is { } bad)
            throw new DomainException($"\"{bad.Question}\": answer Yes, No or N/A.");
        if (answers.FirstOrDefault(a => a.Answer == ChecklistAnswerValue.No && string.IsNullOrWhiteSpace(a.Remarks)) is { } no)
            throw new DomainException($"\"{no.Question}\": a No needs a remark.");
        return answers;
    }

    /// <summary>Replaces the answers of one checklist on one document (inside the caller's transaction and lock).</summary>
    public static async Task ReplaceAsync(ErpDbContext db, string kind, Guid documentId, IReadOnlyList<ChecklistAnswerRequest> answers,
        CancellationToken ct)
    {
        await db.ChecklistAnswers.Where(a => a.Kind == kind && a.DocumentId == documentId).ExecuteDeleteAsync(ct);
        var known = answers.Where(a => a.QuestionId is not null).Select(a => a.QuestionId!.Value).ToList();
        var existing = await db.ChecklistQuestions.Where(q => known.Contains(q.Id) && q.Kind == kind).Select(q => q.Id).ToListAsync(ct);
        db.ChecklistAnswers.AddRange(answers.Select((a, i) => new ChecklistAnswer
        {
            Kind = kind, DocumentId = documentId, LineNo = i + 1,
            QuestionId = a.QuestionId is { } qid && existing.Contains(qid) ? qid : null,
            Question = a.Question.Trim(), Answer = a.Answer, Remarks = string.IsNullOrWhiteSpace(a.Remarks) ? null : a.Remarks.Trim(),
        }));
    }
}
