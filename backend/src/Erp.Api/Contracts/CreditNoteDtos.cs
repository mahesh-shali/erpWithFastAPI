using System.ComponentModel.DataAnnotations;

namespace Erp.Api.Contracts;

// ---------- Credit notes ----------
/// <param name="SalesInvoiceLineId">A line of an issued sales invoice of the customer.</param>
/// <param name="Rate">Sales Return: the rate credited per unit (starts from the invoice's). Rate Difference: the difference per unit.</param>
public record CreditNoteLineRequest([Required] Guid SalesInvoiceLineId, [Range(1, 1_000_000)] int Quantity, [Range(0.01, 10_000_000)] decimal Rate);

/// <param name="Kind">"Sales Return" or "Rate Difference".</param>
/// <param name="NoteDate">Null = today.</param>
/// <param name="StoreId">Sales Return: where the goods come back in (null = the default store).</param>
public record UpsertCreditNoteRequest(
    [Required] Guid CustomerId,
    [Required, MaxLength(20)] string Kind,
    DateOnly? NoteDate,
    Guid? StoreId,
    [Required, MinLength(3), MaxLength(200)] string Reason,
    [MaxLength(500)] string? Remarks,
    [Required, MinLength(1)] List<CreditNoteLineRequest> Lines);

public record CreditNoteLineDto(Guid Id, int LineNo, Guid SalesInvoiceLineId, Guid SalesInvoiceId, string InvoiceNumber, Guid ProductId,
    string Sku, string ProductName, string? Uom, string? HsnCode, int Quantity, decimal Rate, decimal DiscountPercent, decimal TaxRate,
    decimal Amount, decimal TaxAmount);
public record CreditNoteDto(Guid Id, string Number, string Kind, string Status, Guid CustomerId, string CustomerName, string? CustomerState,
    string? CustomerTaxId, DateOnly NoteDate, Guid? StoreId, string? Store, string Reason, string? Remarks, decimal SubTotal, decimal TaxTotal,
    decimal RoundOff, decimal GrandTotal, bool IsInterState, string AmountInWords, string? CreatedBy, DateTime CreatedAt,
    DateTime? SubmittedAt, DateTime? CancelledAt, IReadOnlyList<CreditNoteLineDto> Lines);
public record CreditNoteSummaryDto(Guid Id, string Number, string Kind, string Status, DateOnly NoteDate, string CustomerName, string Reason,
    int LineCount, decimal GrandTotal, DateTime CreatedAt);

/// <summary>An issued invoice line a credit note can be raised on.</summary>
/// <param name="Returnable">Invoiced − returned quantity.</param>
/// <param name="Creditable">Taxable amount not yet credited.</param>
public record CreditNoteSourceLineDto(Guid SalesInvoiceLineId, Guid SalesInvoiceId, string InvoiceNumber, DateOnly InvoiceDate, Guid ProductId,
    string Sku, string ProductName, string? Uom, int Quantity, int Returnable, decimal Rate, decimal DiscountPercent, decimal TaxRate,
    decimal Creditable);
