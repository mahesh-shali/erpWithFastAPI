using System.ComponentModel.DataAnnotations;

namespace Erp.Api.Contracts;

// ---------- Proforma invoices ----------
public record ProformaLineRequest([Required] Guid CustomerPoLineId, [Range(1, 1_000_000)] int Quantity);
/// <param name="AdvancePercent">Advance asked for, 0–100 % of the grand total.</param>
public record UpsertProformaInvoiceRequest(
    [Required] Guid CustomerPoId,
    DateOnly? ProformaDate,
    DateOnly? ValidUntil,
    [Range(0, 100)] decimal AdvancePercent,
    [MaxLength(200)] string? PaymentTerms,
    [MaxLength(500)] string? Remarks,
    [Required, MinLength(1)] List<ProformaLineRequest> Lines);

/// <param name="ToInvoice">What the P.O. line still has to invoice (ordered − invoiced), for the form.</param>
public record ProformaInvoiceLineDto(int LineNo, Guid CustomerPoLineId, Guid ProductId, string Sku, string ProductName, string? Uom,
    string? HsnCode, int Quantity, decimal Rate, decimal TaxRate, decimal Amount, decimal TaxAmount, decimal Total, int ToInvoice);

/// <param name="Status">Draft, Submitted (shown as Issued) or Cancelled.</param>
public record ProformaInvoiceDto(Guid Id, string Number, string Status, DateOnly ProformaDate, DateOnly? ValidUntil, bool IsExpired,
    Guid CustomerPoId, string CustomerPoNumber, string CustomerPoNo, Guid CustomerId, string CustomerName,
    string BillingName, string? BillingAddress, string? BillingTaxId, string? BillingState, string? PaymentTerms, string? Remarks,
    decimal SubTotal, decimal TaxTotal, decimal RoundOff, decimal GrandTotal, decimal AdvancePercent, decimal AdvanceAmount,
    bool IsInterState, string AmountInWords, IReadOnlyList<TaxSummaryRow> TaxSummary, CompanyDto Company,
    string? CreatedBy, DateTime CreatedAt, DateTime? SubmittedAt, DateTime? CancelledAt, IReadOnlyList<ProformaInvoiceLineDto> Lines);

public record ProformaInvoiceSummaryDto(Guid Id, string Number, string Status, DateOnly ProformaDate, DateOnly? ValidUntil, bool IsExpired,
    string CustomerPoNumber, string CustomerName, decimal GrandTotal, decimal AdvanceAmount, DateTime CreatedAt);
