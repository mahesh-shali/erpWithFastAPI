using System.ComponentModel.DataAnnotations;

namespace Erp.Api.Contracts;

// ---------- Leads ----------
/// <param name="Status">New, Contacted or Qualified (Converted and Lost have their own actions).</param>
public record UpsertLeadRequest(
    [Required, MaxLength(200)] string CompanyName,
    [MaxLength(100)] string? ContactName,
    [MaxLength(30)] string? Phone,
    [EmailAddress, MaxLength(320)] string? Email,
    [MaxLength(100)] string? City,
    [MaxLength(100)] string? State,
    [MaxLength(50)] string? Source,
    [MaxLength(1000)] string? Requirement,
    DateOnly? NextFollowUp,
    [MaxLength(20)] string? Status);
/// <param name="CustomerId">Link to this existing customer; null = create a customer from the lead's details.</param>
public record ConvertLeadRequest(Guid? CustomerId);
public record ReasonRequest([Required, MinLength(3), MaxLength(500)] string Reason);
public record LeadDto(Guid Id, string Number, string CompanyName, string? ContactName, string? Phone, string? Email, string? City,
    string? State, string? Source, string? Requirement, DateOnly? NextFollowUp, string Status, string? LostReason, Guid? CustomerId,
    string? CustomerName, string? CreatedBy, DateTime CreatedAt, DateTime? ClosedAt, IReadOnlyList<DocumentLinkDto> Enquiries);
/// <param name="FollowUpDue">Still open and the next follow-up is today or earlier.</param>
public record LeadSummaryDto(Guid Id, string Number, string CompanyName, string? ContactName, string? Phone, string? Source,
    DateOnly? NextFollowUp, bool FollowUpDue, string Status, DateTime CreatedAt);

// ---------- Customer enquiries ----------
/// <param name="ProductId">An item from the master, or null with a Description for an item that doesn't exist yet.</param>
public record EnquiryLineRequest(Guid? ProductId, [MaxLength(300)] string? Description, [Range(1, 1_000_000)] int Quantity,
    [Range(0, 10_000_000)] decimal? TargetRate = null);
public record UpsertEnquiryRequest(
    [Required] Guid CustomerId,
    Guid? LeadId,
    DateOnly? EnquiryDate,
    [MaxLength(50)] string? CustomerRef,
    DateOnly? RequiredBy,
    [MaxLength(500)] string? Remarks,
    [Required, MinLength(1)] List<EnquiryLineRequest> Lines);
public record ChecklistAnswerRequest(Guid? QuestionId, [Required, MaxLength(300)] string Question, [Required, MaxLength(10)] string Answer,
    [MaxLength(300)] string? Remarks);
/// <param name="Result">Feasible or Not Feasible.</param>
/// <summary>The result of a checklist recorded on a document (contract review, risk analysis) with its answers.</summary>
public record ChecklistResultRequest([Required, MaxLength(30)] string Result, [MaxLength(1000)] string? Remarks,
    [Required] List<ChecklistAnswerRequest> Answers);
/// <summary>A checklist recorded on a document: result, remarks, who and when, and the answers.</summary>
public record ChecklistResultDto(string Result, string? Remarks, string? By, DateTime? At, IReadOnlyList<ChecklistAnswerDto> Answers);
public record FeasibilityRequest([Required, MaxLength(20)] string Result, [MaxLength(1000)] string? Remarks,
    [Required] List<ChecklistAnswerRequest> Answers);
public record EnquiryLineDto(Guid Id, int LineNo, Guid? ProductId, string? Sku, string? ProductName, string? Uom, string? Description,
    int Quantity, decimal? TargetRate);
public record ChecklistAnswerDto(int LineNo, Guid? QuestionId, string Question, string Answer, string? Remarks);
public record EnquiryDto(Guid Id, string Number, Guid CustomerId, string CustomerName, Guid? LeadId, string? LeadNumber, DateOnly EnquiryDate,
    string? CustomerRef, DateOnly? RequiredBy, string? Remarks, string Status, string? RegretReason, string Feasibility,
    string? FeasibilityRemarks, string? FeasibilityBy, DateTime? FeasibilityAt, string? CreatedBy, DateTime CreatedAt, DateTime? ClosedAt,
    IReadOnlyList<EnquiryLineDto> Lines, IReadOnlyList<ChecklistAnswerDto> FeasibilityAnswers, IReadOnlyList<DocumentLinkDto> Quotations);
public record EnquirySummaryDto(Guid Id, string Number, string CustomerName, DateOnly EnquiryDate, string? CustomerRef, DateOnly? RequiredBy,
    string Status, string Feasibility, int LineCount, DateTime CreatedAt);

// ---------- Checklist master ----------
public record UpsertChecklistQuestionRequest([Required, MaxLength(30)] string Kind, [Required, MaxLength(300)] string Question,
    int SortOrder = 0, bool IsActive = true);
public record ChecklistQuestionDto(Guid Id, string Kind, string Question, int SortOrder, bool IsActive);
public record AddStandardChecklistRequest([Required, MaxLength(30)] string Kind);
