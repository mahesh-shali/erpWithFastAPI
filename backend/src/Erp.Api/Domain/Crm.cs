namespace Erp.Api.Domain;

public static class LeadStatus
{
    public const string New = "New";
    public const string Contacted = "Contacted";
    public const string Qualified = "Qualified";
    /// <summary>Became (or was linked to) a customer.</summary>
    public const string Converted = "Converted";
    public const string Lost = "Lost";
    public static readonly string[] All = [New, Contacted, Qualified, Converted, Lost];
    /// <summary>The statuses a user sets by editing; Converted and Lost have their own actions.</summary>
    public static readonly string[] Editable = [New, Contacted, Qualified];
}

/// <summary>Sales › Orders › Leads (LD/001/2026-27): a prospect before it is a customer.</summary>
public class Lead : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Number { get; set; } = default!;
    public string CompanyName { get; set; } = default!;
    public string? ContactName { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? City { get; set; }
    public string? State { get; set; }
    /// <summary>Where the lead came from (Website, Referral, Exhibition…; free text with suggestions).</summary>
    public string? Source { get; set; }
    public string? Requirement { get; set; }
    public DateOnly? NextFollowUp { get; set; }
    public string Status { get; set; } = LeadStatus.New;
    public string? LostReason { get; set; }
    /// <summary>The customer it became (set on convert).</summary>
    public Guid? CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ClosedAt { get; set; }
}

public static class EnquiryStatus
{
    public const string Open = "Open";
    /// <summary>A quotation has been made from it.</summary>
    public const string Quoted = "Quoted";
    /// <summary>We declined to quote (reason in RegretReason).</summary>
    public const string Regretted = "Regretted";
    public static readonly string[] All = [Open, Quoted, Regretted];
}

public static class FeasibilityResult
{
    public const string Pending = "Pending";
    public const string Feasible = "Feasible";
    public const string NotFeasible = "Not Feasible";
    public static readonly string[] All = [Pending, Feasible, NotFeasible];
}

/// <summary>
/// Sales › Orders › Customer Enquiries (EN/001/2026-27): what a customer asks a price for. A feasibility study (checklist
/// of the Feasibility kind + result) is recorded on it; a quotation can be made only from a feasible, open enquiry.
/// </summary>
public class CustomerEnquiry : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Number { get; set; } = default!;
    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public Guid? LeadId { get; set; }
    public Lead? Lead { get; set; }
    public DateOnly EnquiryDate { get; set; }
    /// <summary>The customer's own enquiry / RFQ number.</summary>
    public string? CustomerRef { get; set; }
    public DateOnly? RequiredBy { get; set; }
    public string? Remarks { get; set; }
    public string Status { get; set; } = EnquiryStatus.Open;
    public string? RegretReason { get; set; }
    public string Feasibility { get; set; } = FeasibilityResult.Pending;
    public string? FeasibilityRemarks { get; set; }
    public Guid? FeasibilityByUserId { get; set; }
    public DateTime? FeasibilityAt { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ClosedAt { get; set; }
    public List<CustomerEnquiryLine> Lines { get; set; } = [];
}

/// <summary>An enquiry line: an item from the master, or a free description when the item doesn't exist yet.</summary>
public class CustomerEnquiryLine : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid CustomerEnquiryId { get; set; }
    public int LineNo { get; set; }
    public Guid? ProductId { get; set; }
    public Product? Product { get; set; }
    public string? Description { get; set; }
    public int Quantity { get; set; }
    /// <summary>The customer's target price, if given.</summary>
    public decimal? TargetRate { get; set; }
}

public static class ChecklistKind
{
    public const string Feasibility = "Feasibility";
    public const string ContractReview = "Contract Review";
    public const string RiskAnalysis = "Risk Analysis";
    public static readonly string[] All = [Feasibility, ContractReview, RiskAnalysis];
}

/// <summary>Contract review of a confirmed Customer P.O.: can we meet what the customer ordered?</summary>
public static class ContractReviewResult
{
    public const string Accepted = "Accepted";
    /// <summary>Accepted with deviations agreed with the customer (recorded in the remarks).</summary>
    public const string WithDeviations = "Accepted with Deviations";
    public const string NotAccepted = "Not Accepted";
    public static readonly string[] All = [Accepted, WithDeviations, NotAccepted];
    public static bool Accepts(string? result) => result is Accepted or WithDeviations;
}

/// <summary>Risk analysis of a confirmed Customer P.O., after an accepting contract review.</summary>
public static class RiskLevel
{
    public const string Low = "Low";
    public const string Medium = "Medium";
    public const string High = "High";
    public static readonly string[] All = [Low, Medium, High];
}

public static class ChecklistAnswerValue
{
    public const string Yes = "Yes";
    public const string No = "No";
    public const string NotApplicable = "N/A";
    public static readonly string[] All = [Yes, No, NotApplicable];
}

/// <summary>Master › General › Checklists: the questions of a feasibility study, contract review or risk analysis.</summary>
public class ChecklistQuestion : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Kind { get; set; } = default!;
    public string Question { get; set; } = default!;
    public int SortOrder { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// One answered question of a checklist recorded on a document (a feasibility study on an enquiry; contract review and
/// risk analysis on a customer P.O.). The question text is copied, so later master edits don't change past records.
/// </summary>
public class ChecklistAnswer : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Kind { get; set; } = default!;
    /// <summary>The enquiry or customer P.O. the checklist was recorded on.</summary>
    public Guid DocumentId { get; set; }
    public int LineNo { get; set; }
    public Guid? QuestionId { get; set; }
    public string Question { get; set; } = default!;
    public string Answer { get; set; } = default!;
    public string? Remarks { get; set; }
}
