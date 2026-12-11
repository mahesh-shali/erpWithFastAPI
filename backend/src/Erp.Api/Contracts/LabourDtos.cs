using System.ComponentModel.DataAnnotations;

namespace Erp.Api.Contracts;

// ---------- Labour Work Orders (GRN cum DC) ----------
/// <param name="Rate">Labour charge per unit.</param>
/// <param name="TaxRate">GST % of the job-work service.</param>
public record LabourWorkOrderLineRequest(
    [Required] Guid ProductId,
    [Required, MinLength(2), MaxLength(200)] string Process,
    [Range(1, 1_000_000)] int Quantity,
    [Range(0, 10_000_000)] decimal Rate,
    [Range(0, 100)] decimal TaxRate,
    [MaxLength(20)] string? SacCode);

/// <param name="ReceivedDate">Null = today.</param>
/// <param name="StoreId">Where the material is kept (null = the default store).</param>
public record UpsertLabourWorkOrderRequest(
    [Required] Guid CustomerId,
    DateOnly? ReceivedDate,
    [Required, MinLength(1), MaxLength(50)] string CustomerDcNo,
    DateOnly? CustomerDcDate,
    [MaxLength(50)] string? CustomerPoRef,
    Guid? StoreId,
    [MaxLength(500)] string? Remarks,
    [Required, MinLength(1)] List<LabourWorkOrderLineRequest> Lines);

/// <param name="Pending">Received − returned: still with us.</param>
public record LabourWorkOrderLineDto(Guid Id, int LineNo, Guid ProductId, string Sku, string ProductName, string? Uom, string Process,
    int Quantity, decimal Rate, decimal TaxRate, string? SacCode, int ReturnedQty, int Pending);
/// <param name="Challans">Labour Delivery Challans returning its material (Detail = quantity).</param>
/// <param name="Invoices">Labour Invoices billing those challans.</param>
public record LabourWorkOrderDto(Guid Id, string Number, string Status, Guid CustomerId, string CustomerName, DateOnly ReceivedDate,
    string CustomerDcNo, DateOnly? CustomerDcDate, string? CustomerPoRef, Guid StoreId, string Store, string? Remarks, string? CreatedBy,
    DateTime CreatedAt, DateTime? SubmittedAt, DateTime? CompletedAt, DateTime? CancelledAt, IReadOnlyList<LabourWorkOrderLineDto> Lines,
    IReadOnlyList<DocumentLinkDto> Challans, IReadOnlyList<DocumentLinkDto> Invoices);
public record LabourWorkOrderSummaryDto(Guid Id, string Number, string Status, DateOnly ReceivedDate, string CustomerName, string CustomerDcNo,
    int Received, int Returned, DateTime CreatedAt);

// ---------- Labour Delivery Challans ----------
public record LabourChallanLineRequest([Required] Guid LabourWorkOrderLineId, [Range(1, 1_000_000)] int Quantity);
public record UpsertLabourChallanRequest(
    [Required] Guid LabourWorkOrderId,
    DateOnly? ChallanDate,
    [MaxLength(30)] string? VehicleNo,
    [MaxLength(500)] string? Remarks,
    [Required, MinLength(1)] List<LabourChallanLineRequest> Lines);

/// <param name="Pending">The order line's received − returned, now (for editing a draft).</param>
/// <param name="Rate">The order line's labour charge per unit (the invoice starts from it), with its GST % and SAC.</param>
public record LabourChallanLineDto(Guid Id, int LineNo, Guid LabourWorkOrderLineId, Guid ProductId, string Sku, string ProductName, string? Uom,
    string Process, int Quantity, int InvoicedQty, int Pending, decimal Rate, decimal TaxRate, string? SacCode);
public record LabourChallanDto(Guid Id, string Number, string Status, Guid LabourWorkOrderId, string LabourWorkOrderNumber, string CustomerDcNo,
    Guid CustomerId, string CustomerName, DateOnly ChallanDate, string? VehicleNo, string? Remarks, string? CreatedBy, DateTime CreatedAt,
    DateTime? SubmittedAt, DateTime? CancelledAt, IReadOnlyList<LabourChallanLineDto> Lines, IReadOnlyList<DocumentLinkDto> Invoices);
/// <param name="ToInvoice">Quantity not yet billed on submitted Labour Invoices.</param>
public record LabourChallanSummaryDto(Guid Id, string Number, string Status, DateOnly ChallanDate, string CustomerName, Guid CustomerId,
    string LabourWorkOrderNumber, int Quantity, int ToInvoice, DateTime CreatedAt);

// ---------- Labour Invoices ----------
public record LabourInvoiceLineRequest([Required] Guid LabourChallanLineId, [Range(1, 1_000_000)] int Quantity,
    [Range(0, 10_000_000)] decimal Rate, [Range(0, 100)] decimal TaxRate);
/// <param name="DueDate">Null = invoice date + the customer's payment terms.</param>
public record UpsertLabourInvoiceRequest(
    [Required] Guid LabourChallanId,
    DateOnly? InvoiceDate,
    DateOnly? DueDate,
    [MaxLength(500)] string? Remarks,
    [Required, MinLength(1)] List<LabourInvoiceLineRequest> Lines);

public record LabourInvoiceLineDto(int LineNo, Guid LabourChallanLineId, Guid ProductId, string Sku, string ProductName, string? Uom,
    string Process, string? SacCode, int Quantity, decimal Rate, decimal TaxRate, decimal Amount, decimal TaxAmount, decimal Total);
public record LabourInvoiceDto(Guid Id, string Number, string Status, Guid LabourChallanId, string LabourChallanNumber, Guid LabourWorkOrderId,
    string LabourWorkOrderNumber, string CustomerDcNo, Guid CustomerId, string CustomerName, DateOnly InvoiceDate, DateOnly DueDate,
    string BillingName, string? BillingAddress, string? BillingTaxId, string? BillingState, string? Remarks, decimal SubTotal, decimal TaxTotal,
    decimal RoundOff, decimal GrandTotal, bool InterState, string AmountInWords, IReadOnlyList<TaxSummaryRow> TaxSummary, CompanyDto Company,
    string? CreatedBy, DateTime CreatedAt, DateTime? SubmittedAt, DateTime? CancelledAt, IReadOnlyList<LabourInvoiceLineDto> Lines);
public record LabourInvoiceSummaryDto(Guid Id, string Number, string Status, DateOnly InvoiceDate, string CustomerName, string LabourChallanNumber,
    decimal GrandTotal, DateTime CreatedAt);
