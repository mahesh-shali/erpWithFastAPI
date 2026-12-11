using System.ComponentModel.DataAnnotations;

namespace Erp.Api.Contracts;

// ---------- Purchase Orders ----------
/// <param name="TaxRate">Null = the item's GST rate.</param>
/// <param name="DueDate">Null = the order's delivery date.</param>
public record PurchaseOrderLineRequest([Required] Guid ProductId, [Range(1, 1_000_000)] int Quantity,
    [Range(0, 10_000_000)] decimal Rate, [Range(0, 100)] decimal DiscountPercent = 0, [Range(0, 100)] decimal? TaxRate = null,
    DateOnly? DueDate = null);

/// <param name="PoType">"Purchase" or "Subcontract".</param>
/// <param name="PoDate">Null = today.</param>
public record UpsertPurchaseOrderRequest(
    [Required] Guid VendorId,
    [Required, MaxLength(20)] string PoType,
    DateOnly? PoDate,
    DateOnly? DeliveryDate,
    [MaxLength(50)] string? VendorQuoteRef,
    [MaxLength(200)] string? PaymentTerms,
    [MaxLength(200)] string? DeliveryTerms,
    [MaxLength(500)] string? Remarks,
    [Range(0, 100_000_000)] decimal Freight,
    [Range(0, 100_000_000)] decimal PackingForwarding,
    [Range(0, 100_000_000)] decimal Insurance,
    [Range(0, 100_000_000)] decimal OtherCharges,
    [Required, MinLength(1)] List<PurchaseOrderLineRequest> Lines);

/// <param name="Pending">Ordered − received (never below 0).</param>
public record PurchaseOrderLineDto(Guid Id, int LineNo, Guid ProductId, string Sku, string ProductName, string? Uom, string? HsnCode,
    int Quantity, decimal Rate, decimal DiscountPercent, decimal TaxRate, decimal Amount, decimal TaxAmount, DateOnly? DueDate,
    int ReceivedQty, int Pending);

/// <param name="IsInterState">Vendor in another state than the company: IGST; otherwise CGST + SGST (half each).</param>
/// <param name="ChargesTax">GST on freight, P&amp;F and insurance (included in TaxTotal).</param>
/// <param name="Receipts">GRNs against the order (Amount = quantity received).</param>
public record PurchaseOrderDto(Guid Id, string Number, string PoType, Guid VendorId, string VendorName, string? VendorState,
    string? VendorTaxId, DateOnly PoDate, DateOnly? DeliveryDate, string? VendorQuoteRef, string? PaymentTerms, string? DeliveryTerms,
    string? Remarks, string Status, string ApprovalStatus, string? ApprovedBy, DateTime? ApprovedAt, string? ApprovalRemarks,
    decimal GrossTotal, decimal DiscountTotal, decimal SubTotal, decimal Freight, decimal PackingForwarding, decimal Insurance,
    decimal TaxableTotal, decimal ChargesTax, decimal TaxTotal, decimal OtherCharges, decimal RoundOff, decimal GrandTotal,
    bool IsInterState, string AmountInWords, string? CreatedBy, DateTime CreatedAt, DateTime? ClosedAt,
    IReadOnlyList<PurchaseOrderLineDto> Lines, IReadOnlyList<DocumentLinkDto> Receipts);

public record PurchaseOrderSummaryDto(Guid Id, string Number, string PoType, string VendorName, DateOnly PoDate,
    DateOnly? DeliveryDate, string Status, string ApprovalStatus, int LineCount, decimal GrandTotal, int OrderedQty, int ReceivedQty,
    DateTime CreatedAt);

// ---------- Approvals (Planning › Authorisation) ----------
/// <summary>One document waiting for approval. Type is a key such as "purchase-order".</summary>
public record PendingApprovalDto(string Type, string TypeName, Guid Id, string Number, DateOnly Date, string Party, decimal Amount,
    string? CreatedBy, DateTime CreatedAt, string Route);
public record ApprovalTypeDto(string Type, string Name, int Pending);
public record RejectRequest([Required, MinLength(3), MaxLength(500)] string Reason);
/// <summary>Result of an approve/reject: the document's new approval state.</summary>
public record ApprovalResultDto(string Type, Guid Id, string Number, string ApprovalStatus);

// ---------- Goods Received Notes ----------
public record GoodsReceiptLineRequest([Required] Guid PurchaseOrderLineId, [Range(1, 1_000_000)] int Quantity,
    [MaxLength(200)] string? Remarks = null);
/// <param name="GrnDate">Null = today.</param>
public record UpsertGoodsReceiptRequest(
    [Required] Guid PurchaseOrderId,
    DateOnly? GrnDate,
    [MaxLength(50)] string? VendorDocNo,
    DateOnly? VendorDocDate,
    [MaxLength(20)] string? VehicleNo,
    [MaxLength(500)] string? Remarks,
    [Required, MinLength(1)] List<GoodsReceiptLineRequest> Lines);

/// <param name="ReceivedOnPo">All submitted GRNs of the PO line (including this one once submitted).</param>
/// <param name="PendingOnPo">Ordered − received on the PO line, now.</param>
/// <param name="CreditedQty">Accepted quantity already taken into stores by submitted Store Credit Notes.</param>
public record GoodsReceiptLineDto(Guid Id, int LineNo, Guid PurchaseOrderLineId, Guid ProductId, string Sku, string ProductName,
    string? Uom, int OrderedQty, int ReceivedOnPo, int PendingOnPo, int Quantity, string? Remarks,
    int AcceptedQty, int RejectedQty, string? RejectionReason, int CreditedQty, int BilledQty, int ReturnedQty);
/// <param name="CreditNotes">Store Credit Notes raised against this GRN (Detail = store).</param>
/// <param name="Bills">Purchase Bills that include this GRN (Detail = vendor invoice no.).</param>
/// <param name="DebitNotes">Rejection debit notes returning its rejected material (Detail = reason).</param>
public record GoodsReceiptDto(Guid Id, string Number, string Status, Guid PurchaseOrderId, string PoNumber, string PoType,
    Guid VendorId, string VendorName, DateOnly GrnDate, string? VendorDocNo, DateOnly? VendorDocDate, string? VehicleNo,
    string? Remarks, int TotalQty, string? CreatedBy, DateTime CreatedAt, DateTime? SubmittedAt, DateTime? CancelledAt,
    string InspectionStatus, string? InspectedBy, DateTime? InspectedAt, string? InspectionRemarks,
    IReadOnlyList<GoodsReceiptLineDto> Lines, IReadOnlyList<DocumentLinkDto> CreditNotes, IReadOnlyList<DocumentLinkDto> Bills,
    IReadOnlyList<DocumentLinkDto> DebitNotes);
public record GoodsReceiptSummaryDto(Guid Id, string Number, string Status, DateOnly GrnDate, string PoNumber, string VendorName,
    string? VendorDocNo, int LineCount, int TotalQty, DateTime CreatedAt, string InspectionStatus, int AcceptedQty, int RejectedQty);

// ---------- Incoming inspection ----------
public record InspectionLineRequest([Required] Guid GoodsReceiptLineId, [Range(0, 1_000_000)] int AcceptedQty,
    [Range(0, 1_000_000)] int RejectedQty, [MaxLength(200)] string? RejectionReason = null);
/// <summary>The result for every line of the GRN: accepted + rejected = received, a reason for any rejection.</summary>
public record RecordInspectionRequest([MaxLength(500)] string? Remarks, [Required, MinLength(1)] List<InspectionLineRequest> Lines);

// ---------- Store Credit Notes ----------
public record StoreCreditNoteLineRequest([Required] Guid GoodsReceiptLineId, [Range(1, 1_000_000)] int Quantity);
/// <param name="ScnDate">Null = today.</param>
public record UpsertStoreCreditNoteRequest(
    [Required] Guid GoodsReceiptId,
    [Required] Guid StoreId,
    DateOnly? ScnDate,
    [MaxLength(500)] string? Remarks,
    [Required, MinLength(1)] List<StoreCreditNoteLineRequest> Lines);

/// <param name="PendingQty">Accepted − already credited on the GRN line, now.</param>
public record StoreCreditNoteLineDto(Guid Id, int LineNo, Guid GoodsReceiptLineId, Guid ProductId, string Sku, string ProductName,
    string? Uom, int AcceptedQty, int CreditedQty, int PendingQty, int Quantity, decimal Rate, decimal Amount);
public record StoreCreditNoteDto(Guid Id, string Number, string Status, Guid GoodsReceiptId, string GrnNumber, string PoNumber,
    Guid VendorId, string VendorName, Guid StoreId, string StoreName, DateOnly ScnDate, string? Remarks, int TotalQty,
    decimal TotalValue, string? CreatedBy, DateTime CreatedAt, DateTime? SubmittedAt, DateTime? CancelledAt,
    IReadOnlyList<StoreCreditNoteLineDto> Lines);
public record StoreCreditNoteSummaryDto(Guid Id, string Number, string Status, DateOnly ScnDate, string GrnNumber, string VendorName,
    string StoreName, int TotalQty, decimal TotalValue, DateTime CreatedAt);
/// <summary>An inspected GRN with accepted quantity not yet taken into stores.</summary>
public record CreditableReceiptDto(Guid Id, string Number, DateOnly GrnDate, string PoNumber, string VendorName, int PendingQty);
/// <summary>A GRN line as a Store Credit Note sees it: what can still go into stores, at which rate.</summary>
public record CreditableLineDto(Guid GoodsReceiptLineId, int LineNo, Guid ProductId, string Sku, string ProductName, string? Uom,
    int AcceptedQty, int CreditedQty, int PendingQty, decimal Rate);

// ---------- Purchase Bills ----------
/// <param name="Rate">The vendor's invoice rate (the form starts from the PO line's).</param>
public record PurchaseBillLineRequest([Required] Guid GoodsReceiptLineId, [Range(1, 1_000_000)] int Quantity,
    [Range(0, 10_000_000)] decimal Rate, [Range(0, 100)] decimal DiscountPercent, [Range(0, 100)] decimal TaxRate);

/// <param name="BillDate">Null = today.</param>
/// <param name="DueDate">Null = vendor invoice date + the vendor's payment terms.</param>
public record UpsertPurchaseBillRequest(
    [Required] Guid VendorId,
    DateOnly? BillDate,
    [Required, MaxLength(50)] string VendorInvoiceNo,
    [Required] DateOnly VendorInvoiceDate,
    DateOnly? DueDate,
    [MaxLength(500)] string? Remarks,
    [Range(0, 100_000_000)] decimal Freight,
    [Range(0, 100_000_000)] decimal PackingForwarding,
    [Range(0, 100_000_000)] decimal Insurance,
    [Range(0, 100_000_000)] decimal OtherCharges,
    [Required, MinLength(1)] List<PurchaseBillLineRequest> Lines);

/// <param name="AcceptedQty">Accepted on the GRN line.</param>
/// <param name="BilledQty">Already on submitted bills (this one included once submitted).</param>
/// <param name="PoRate">The PO line's rate, to compare with the vendor's.</param>
public record PurchaseBillLineDto(Guid Id, int LineNo, Guid GoodsReceiptLineId, Guid GoodsReceiptId, string GrnNumber, string PoNumber,
    Guid ProductId, string Sku, string ProductName, string? Uom, string? HsnCode, int AcceptedQty, int BilledQty, int PendingQty,
    int Quantity, decimal PoRate, decimal Rate, decimal DiscountPercent, decimal TaxRate, decimal Amount, decimal TaxAmount,
    decimal DebitedAmount);

/// <param name="IsInterState">Vendor in another state than the company: IGST; otherwise CGST + SGST.</param>
/// <param name="DebitNotes">Rate Difference debit notes against the bill (Detail = reason).</param>
public record PurchaseBillDto(Guid Id, string Number, string Status, Guid VendorId, string VendorName, string? VendorState,
    string? VendorTaxId, DateOnly BillDate, string VendorInvoiceNo, DateOnly VendorInvoiceDate, DateOnly? DueDate, string? Remarks,
    decimal GrossTotal, decimal DiscountTotal, decimal SubTotal, decimal Freight, decimal PackingForwarding, decimal Insurance,
    decimal TaxableTotal, decimal ChargesTax, decimal TaxTotal, decimal OtherCharges, decimal RoundOff, decimal GrandTotal,
    bool IsInterState, string AmountInWords, string? CreatedBy, DateTime CreatedAt, DateTime? SubmittedAt, DateTime? CancelledAt,
    IReadOnlyList<PurchaseBillLineDto> Lines, IReadOnlyList<DocumentLinkDto> DebitNotes);

public record PurchaseBillSummaryDto(Guid Id, string Number, string Status, DateOnly BillDate, string VendorName, string VendorInvoiceNo,
    DateOnly VendorInvoiceDate, DateOnly? DueDate, int LineCount, decimal GrandTotal, DateTime CreatedAt);

/// <summary>Accepted quantity of an inspected GRN line not yet billed, with the PO line's rate, discount and GST.</summary>
public record BillableLineDto(Guid GoodsReceiptLineId, Guid GoodsReceiptId, string GrnNumber, DateOnly GrnDate, string PoNumber,
    Guid ProductId, string Sku, string ProductName, string? Uom, string? HsnCode, int AcceptedQty, int BilledQty, int PendingQty,
    decimal Rate, decimal DiscountPercent, decimal TaxRate);

// ---------- Debit Notes ----------
/// <param name="SourceLineId">A GRN line (Rejection) or a purchase bill line (Rate Difference).</param>
/// <param name="Rate">Rejection: the rate per unit (starts from the PO's). Rate Difference: the difference per unit.</param>
public record DebitNoteLineRequest([Required] Guid SourceLineId, [Range(1, 1_000_000)] int Quantity, [Range(0.01, 10_000_000)] decimal Rate);

/// <param name="Kind">"Rejection" or "Rate Difference".</param>
/// <param name="NoteDate">Null = today.</param>
public record UpsertDebitNoteRequest(
    [Required] Guid VendorId,
    [Required, MaxLength(20)] string Kind,
    DateOnly? NoteDate,
    [Required, MinLength(3), MaxLength(200)] string Reason,
    [MaxLength(500)] string? Remarks,
    [Required, MinLength(1)] List<DebitNoteLineRequest> Lines);

/// <param name="SourceNumber">GRN number (Rejection) or bill number (Rate Difference).</param>
public record DebitNoteLineDto(Guid Id, int LineNo, Guid SourceLineId, Guid SourceDocumentId, string SourceNumber, Guid ProductId,
    string Sku, string ProductName, string? Uom, int Quantity, decimal Rate, decimal DiscountPercent, decimal TaxRate, decimal Amount,
    decimal TaxAmount);
public record DebitNoteDto(Guid Id, string Number, string Kind, string Status, Guid VendorId, string VendorName, string? VendorState,
    string? VendorTaxId, DateOnly NoteDate, string Reason, string? Remarks, decimal SubTotal, decimal TaxTotal, decimal RoundOff,
    decimal GrandTotal, bool IsInterState, string AmountInWords, string? CreatedBy, DateTime CreatedAt, DateTime? SubmittedAt,
    DateTime? CancelledAt, IReadOnlyList<DebitNoteLineDto> Lines);
public record DebitNoteSummaryDto(Guid Id, string Number, string Kind, string Status, DateOnly NoteDate, string VendorName, string Reason,
    int LineCount, decimal GrandTotal, DateTime CreatedAt);

/// <summary>A line a debit note can be raised on, for either kind.</summary>
/// <param name="Available">Rejection: rejected − returned quantity. Rate Difference: the billed quantity.</param>
/// <param name="AmountLeft">Rate Difference: the bill line's amount not yet debited (Rejection: 0).</param>
/// <param name="Detail">Rejection: the rejection reason. Rate Difference: the vendor invoice no.</param>
public record DebitableLineDto(Guid SourceLineId, Guid SourceDocumentId, string SourceNumber, DateOnly SourceDate, string? Detail,
    Guid ProductId, string Sku, string ProductName, string? Uom, int Available, decimal Rate, decimal DiscountPercent, decimal TaxRate,
    decimal AmountLeft);

// ---------- Subcontract (orders = Subcontract P.O.s seen from the material side, challans = material sent out) ----------
/// <param name="PurchaseOrderLineId">The P.O. line (processed item) the material is sent for.</param>
/// <param name="ProductId">The material sent.</param>
public record SubcontractChallanLineRequest([Required] Guid PurchaseOrderLineId, [Required] Guid ProductId,
    [Range(1, 1_000_000)] int Quantity, [MaxLength(200)] string? Remarks);

public record UpsertSubcontractChallanRequest(
    [Required] Guid PurchaseOrderId,
    [Required] Guid StoreId,
    DateOnly? ChallanDate,
    [MaxLength(30)] string? VehicleNo,
    [MaxLength(500)] string? Remarks,
    [Required, MinLength(1)] List<SubcontractChallanLineRequest> Lines);

/// <param name="InStore">Quantity of the material in the challan's store now.</param>
/// <param name="Rate">Valuation rate the material left at (0 on a draft).</param>
public record SubcontractChallanLineDto(Guid Id, int LineNo, Guid PurchaseOrderLineId, string ForSku, string ForName, Guid ProductId,
    string Sku, string ProductName, string? Uom, int Quantity, int InStore, decimal Rate, decimal Amount, string? Remarks);
public record SubcontractChallanDto(Guid Id, string Number, string Status, Guid PurchaseOrderId, string PoNumber, Guid VendorId,
    string VendorName, Guid StoreId, string StoreName, DateOnly ChallanDate, string? VehicleNo, string? Remarks, int TotalQty,
    decimal TotalValue, string? CreatedBy, DateTime CreatedAt, DateTime? SubmittedAt, DateTime? CancelledAt,
    IReadOnlyList<SubcontractChallanLineDto> Lines);
public record SubcontractChallanSummaryDto(Guid Id, string Number, string Status, DateOnly ChallanDate, string PoNumber,
    string VendorName, string StoreName, int TotalQty, decimal TotalValue, DateTime CreatedAt);

/// <param name="MaterialValue">Value of material sent on submitted challans.</param>
/// <param name="CanSendMaterial">Authorized and still pending: challans can be raised against it.</param>
public record SubcontractOrderSummaryDto(Guid Id, string Number, string VendorName, DateOnly PoDate, DateOnly? DeliveryDate,
    string Status, string ApprovalStatus, int OrderedQty, int ReceivedQty, decimal MaterialValue, int ChallanCount,
    bool CanSendMaterial, DateTime CreatedAt);
public record SubcontractMaterialDto(Guid ProductId, string Sku, string ProductName, string? Uom, int SentQty, decimal Value);
/// <param name="Rate">Processing charge per unit: the P.O. line's amount after discount / quantity.</param>
/// <param name="MaterialRate">Material sent for this line / ordered quantity: added to the rate on the Store Credit Note.</param>
public record SubcontractOrderLineDto(Guid PurchaseOrderLineId, int LineNo, Guid ProductId, string Sku, string ProductName, string? Uom,
    int Quantity, decimal Rate, int ReceivedQty, int Pending, decimal MaterialValue, decimal MaterialRate,
    IReadOnlyList<SubcontractMaterialDto> Materials);
public record SubcontractOrderDto(Guid Id, string Number, Guid VendorId, string VendorName, DateOnly PoDate, DateOnly? DeliveryDate,
    string Status, string ApprovalStatus, decimal GrandTotal, decimal MaterialValue, bool CanSendMaterial,
    IReadOnlyList<SubcontractOrderLineDto> Lines, IReadOnlyList<DocumentLinkDto> Challans, IReadOnlyList<DocumentLinkDto> Receipts);
