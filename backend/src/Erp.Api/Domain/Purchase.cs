namespace Erp.Api.Domain;

// Procure-to-pay (ROADMAP.md, Phase 1):
//
//   Purchase Order (PO/001/2026-27)  approval Pending -> Authorized | Rejected (edit and resubmit)
//                                     status   Pending -> Completed (all received) | Short Closed | Cancelled
//     └─ Goods Received Note -> GRN Inspection -> Store Credit Note (stock in)
//                                              └─ Purchase Bill (the vendor's tax invoice for accepted quantity)
//     Debit Note: rejected quantity returned to the vendor (against the GRN), or a rate difference on a bill
//
// Approval is separate from the document status: Planning › Authorisation approves documents of every type
// (IApprovalService). A PO can be edited or deleted only until it is authorized; material is received only against an
// authorized PO.

/// <summary>Approval state of a document that needs authorisation (Purchase Orders now; Sales P.O., quotations… later).</summary>
public static class ApprovalStatus
{
    public const string Pending = "Pending";
    public const string Authorized = "Authorized";
    /// <summary>Sent back with a reason; saving the document again makes it Pending.</summary>
    public const string Rejected = "Rejected";
    public static readonly string[] All = [Pending, Authorized, Rejected];
}

public static class PurchaseOrderStatus
{
    /// <summary>Open: material still to be received.</summary>
    public const string Pending = "Pending";
    /// <summary>Every line fully received.</summary>
    public const string Completed = "Completed";
    /// <summary>Closed with quantities still open (the rest won't come).</summary>
    public const string ShortClosed = "Short Closed";
    public const string Cancelled = "Cancelled";
    public static readonly string[] All = [Pending, Completed, ShortClosed, Cancelled];
}

public static class PurchaseOrderType
{
    /// <summary>Buying material or items.</summary>
    public const string Purchase = "Purchase";
    /// <summary>Sending material out for a process (job work by the vendor).</summary>
    public const string Subcontract = "Subcontract";
    public static readonly string[] All = [Purchase, Subcontract];
}

/// <summary>Indian financial year, April to March: 2026-04-01 … 2027-03-31 is "2026-27".</summary>
public static class FinancialYear
{
    public static int StartYear(DateOnly date) => date.Month >= 4 ? date.Year : date.Year - 1;
    public static string Label(DateOnly date) { var y = StartYear(date); return $"{y}-{(y + 1) % 100:00}"; }
}

public class PurchaseOrder : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    /// <summary>PO/001/2026-27: numbered per financial year of <see cref="PoDate"/>.</summary>
    public string Number { get; set; } = default!;
    public string PoType { get; set; } = PurchaseOrderType.Purchase;
    public Guid VendorId { get; set; }
    public Vendor? Vendor { get; set; }
    public DateOnly PoDate { get; set; }
    public DateOnly? DeliveryDate { get; set; }
    /// <summary>The vendor's quotation number this order is placed against.</summary>
    public string? VendorQuoteRef { get; set; }
    public string? PaymentTerms { get; set; }
    public string? DeliveryTerms { get; set; }
    public string? Remarks { get; set; }

    public string Status { get; set; } = PurchaseOrderStatus.Pending;
    public string ApprovalStatus { get; set; } = Domain.ApprovalStatus.Pending;
    public Guid? ApprovedByUserId { get; set; }
    /// <summary>When it was authorized or rejected.</summary>
    public DateTime? ApprovedAt { get; set; }
    /// <summary>The reason given on rejection.</summary>
    public string? ApprovalRemarks { get; set; }

    // Totals: lines (after discount) + freight, packing & forwarding, insurance = taxable; + GST; + other charges; round off.
    public decimal GrossTotal { get; set; }
    public decimal DiscountTotal { get; set; }
    public decimal SubTotal { get; set; }
    public decimal Freight { get; set; }
    public decimal PackingForwarding { get; set; }
    public decimal Insurance { get; set; }
    /// <summary>GST on lines plus GST on freight / P&amp;F / insurance (taxed at the highest line rate).</summary>
    public decimal TaxTotal { get; set; }
    /// <summary>Not taxed.</summary>
    public decimal OtherCharges { get; set; }
    public decimal RoundOff { get; set; }
    public decimal GrandTotal { get; set; }

    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ClosedAt { get; set; }
    public List<PurchaseOrderLine> Lines { get; set; } = [];
}

public class PurchaseOrderLine : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid PurchaseOrderId { get; set; }
    public int LineNo { get; set; }
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    public int Quantity { get; set; }
    public decimal Rate { get; set; }
    public decimal DiscountPercent { get; set; }
    public decimal TaxRate { get; set; }
    /// <summary>Quantity × rate less discount (before tax).</summary>
    public decimal Amount { get; set; }
    public decimal TaxAmount { get; set; }
    /// <summary>When this line is wanted (defaults to the PO delivery date).</summary>
    public DateOnly? DueDate { get; set; }
    /// <summary>Sum of goods received against this line (maintained by the GRN service under the PO row lock).</summary>
    public int ReceivedQty { get; set; }
}

/// <summary>
/// Goods Received Note (GRN/001/2026-27): material arriving against an authorized purchase order.
/// Draft (editable) → Submitted (the PO lines' received_qty goes up; the PO completes when all is received) → Cancelled
/// (received_qty goes back down). No stock moves here: accepted quantities go into stores with the Store Credit Note
/// after GRN Inspection (ROADMAP.md).
/// </summary>
public class GoodsReceipt : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Number { get; set; } = default!;
    public Guid PurchaseOrderId { get; set; }
    public PurchaseOrder? PurchaseOrder { get; set; }
    /// <summary>The PO's vendor (copied so lists and reports don't need the PO).</summary>
    public Guid VendorId { get; set; }
    public Vendor? Vendor { get; set; }
    public DateOnly GrnDate { get; set; }
    /// <summary>The vendor's delivery challan or invoice number that came with the material.</summary>
    public string? VendorDocNo { get; set; }
    public DateOnly? VendorDocDate { get; set; }
    public string? VehicleNo { get; set; }
    public string? Remarks { get; set; }
    public string Status { get; set; } = DocStatus.Draft;
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SubmittedAt { get; set; }
    public DateTime? CancelledAt { get; set; }

    // Incoming inspection (Inspection › Incoming Inspection): recorded on a submitted GRN, line by line.
    public string InspectionStatus { get; set; } = Domain.InspectionStatus.Pending;
    public Guid? InspectedByUserId { get; set; }
    public DateTime? InspectedAt { get; set; }
    public string? InspectionRemarks { get; set; }
    public List<GoodsReceiptLine> Lines { get; set; } = [];
}

public class GoodsReceiptLine : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid GoodsReceiptId { get; set; }
    public int LineNo { get; set; }
    public Guid PurchaseOrderLineId { get; set; }
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    /// <summary>Quantity that arrived (before inspection).</summary>
    public int Quantity { get; set; }
    public string? Remarks { get; set; }
    /// <summary>Passed by incoming inspection; accepted + rejected = quantity once inspected.</summary>
    public int AcceptedQty { get; set; }
    public int RejectedQty { get; set; }
    public string? RejectionReason { get; set; }
    /// <summary>Accepted quantity already taken into stores by submitted Store Credit Notes.</summary>
    public int CreditedQty { get; set; }
    /// <summary>Accepted quantity already on submitted Purchase Bills.</summary>
    public int BilledQty { get; set; }
    /// <summary>Rejected quantity already returned to the vendor on submitted Rejection debit notes.</summary>
    public int ReturnedQty { get; set; }
}

public static class InspectionStatus
{
    /// <summary>Not inspected yet (or the GRN is still a draft).</summary>
    public const string Pending = "Pending";
    public const string Inspected = "Inspected";
    public static readonly string[] All = [Pending, Inspected];
}

/// <summary>
/// Store Credit Note (SCN/001/2026-27): takes accepted quantities of an inspected GRN into a store, at the PO line's rate
/// after discount. Draft → Submitted (stock in through <c>IStockPosting</c>, the GRN lines' credited_qty goes up) →
/// Cancelled (the ledger rows are reversed). While one is submitted the GRN can't be cancelled or re-inspected.
/// </summary>
public class StoreCreditNote : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Number { get; set; } = default!;
    public Guid GoodsReceiptId { get; set; }
    public GoodsReceipt? GoodsReceipt { get; set; }
    public Guid VendorId { get; set; }
    public Vendor? Vendor { get; set; }
    public Guid StoreId { get; set; }
    public Store? Store { get; set; }
    public DateOnly ScnDate { get; set; }
    public string? Remarks { get; set; }
    public string Status { get; set; } = DocStatus.Draft;
    /// <summary>Sum of line amounts (quantity × rate).</summary>
    public decimal TotalValue { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SubmittedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public List<StoreCreditNoteLine> Lines { get; set; } = [];
}

public class StoreCreditNoteLine : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid StoreCreditNoteId { get; set; }
    public int LineNo { get; set; }
    public Guid GoodsReceiptLineId { get; set; }
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    public int Quantity { get; set; }
    /// <summary>The PO line's amount / quantity (rate after discount, before tax), plus material / unit on a subcontract line.</summary>
    public decimal Rate { get; set; }
    public decimal Amount { get; set; }
}

/// <summary>
/// Purchase Bill (PB/001/2026-27): the vendor's tax invoice, booked against accepted quantities of that vendor's inspected
/// GRNs (one bill can cover several GRNs and orders). Rates, discount and GST start from the PO line and follow the
/// vendor's invoice. Draft → Submitted (the GRN lines' billed_qty goes up) → Cancelled (back down). Totals as on the PO:
/// freight, P&amp;F and insurance taxed at the highest line rate, other charges untaxed, rounded to the rupee.
/// </summary>
public class PurchaseBill : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Number { get; set; } = default!;
    public Guid VendorId { get; set; }
    public Vendor? Vendor { get; set; }
    /// <summary>Vendor's state and country, copied on save and on submit: they decide CGST + SGST or IGST, so a later edit of the vendor can't change it.</summary>
    public string? VendorState { get; set; }
    public string? VendorCountry { get; set; }
    /// <summary>Our booking date (sets the financial year of the number).</summary>
    public DateOnly BillDate { get; set; }
    public string VendorInvoiceNo { get; set; } = default!;
    public DateOnly VendorInvoiceDate { get; set; }
    /// <summary>Payment due (defaults to the vendor invoice date + the vendor's payment terms).</summary>
    public DateOnly? DueDate { get; set; }
    public string? Remarks { get; set; }
    public string Status { get; set; } = DocStatus.Draft;

    public decimal GrossTotal { get; set; }
    public decimal DiscountTotal { get; set; }
    public decimal SubTotal { get; set; }
    public decimal Freight { get; set; }
    public decimal PackingForwarding { get; set; }
    public decimal Insurance { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal OtherCharges { get; set; }
    public decimal RoundOff { get; set; }
    public decimal GrandTotal { get; set; }

    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SubmittedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public List<PurchaseBillLine> Lines { get; set; } = [];
}

public class PurchaseBillLine : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid PurchaseBillId { get; set; }
    public int LineNo { get; set; }
    public Guid GoodsReceiptLineId { get; set; }
    public Guid GoodsReceiptId { get; set; }
    public Guid PurchaseOrderLineId { get; set; }
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    public int Quantity { get; set; }
    public decimal Rate { get; set; }
    public decimal DiscountPercent { get; set; }
    public decimal TaxRate { get; set; }
    /// <summary>Quantity × rate less discount (before tax).</summary>
    public decimal Amount { get; set; }
    public decimal TaxAmount { get; set; }
    /// <summary>Taxable amount already debited back on submitted Rate Difference debit notes (never above Amount).</summary>
    public decimal DebitedAmount { get; set; }
}

public static class DebitNoteKind
{
    /// <summary>Rejected material goes back to the vendor: lines are GRN lines, quantity ≤ rejected − returned.</summary>
    public const string Rejection = "Rejection";
    /// <summary>The vendor billed too much: lines are purchase bill lines, rate = the difference per unit.</summary>
    public const string RateDifference = "Rate Difference";
    public static readonly string[] All = [Rejection, RateDifference];
}

/// <summary>
/// Debit Note (DN/001/2026-27): what the vendor owes back. A <see cref="DebitNoteKind.Rejection"/> note returns rejected
/// GRN quantity (at the PO line's rate, discount and GST; no stock moves, rejected material never went in); a
/// <see cref="DebitNoteKind.RateDifference"/> note debits part of a submitted purchase bill (rate = difference per unit,
/// GST of the bill line). Draft → Submitted (returned_qty / debited_amount go up) → Cancelled (back down).
/// </summary>
public class DebitNote : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Number { get; set; } = default!;
    public string Kind { get; set; } = DebitNoteKind.Rejection;
    public Guid VendorId { get; set; }
    public Vendor? Vendor { get; set; }
    /// <summary>Vendor's state and country, copied on save and on submit: they decide CGST + SGST or IGST, so a later edit of the vendor can't change it.</summary>
    public string? VendorState { get; set; }
    public string? VendorCountry { get; set; }
    public DateOnly NoteDate { get; set; }
    /// <summary>Why the vendor is debited (printed on the note).</summary>
    public string Reason { get; set; } = default!;
    public string? Remarks { get; set; }
    public string Status { get; set; } = DocStatus.Draft;
    public decimal SubTotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal RoundOff { get; set; }
    public decimal GrandTotal { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SubmittedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public List<DebitNoteLine> Lines { get; set; } = [];
}

public class DebitNoteLine : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid DebitNoteId { get; set; }
    public int LineNo { get; set; }
    /// <summary>Set on Rejection notes.</summary>
    public Guid? GoodsReceiptLineId { get; set; }
    /// <summary>Set on Rate Difference notes.</summary>
    public Guid? PurchaseBillLineId { get; set; }
    /// <summary>The GRN (Rejection) or purchase bill (Rate Difference) the line comes from.</summary>
    public Guid SourceDocumentId { get; set; }
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    public int Quantity { get; set; }
    public decimal Rate { get; set; }
    public decimal DiscountPercent { get; set; }
    public decimal TaxRate { get; set; }
    public decimal Amount { get; set; }
    public decimal TaxAmount { get; set; }
}

/// <summary>
/// Subcontract Challan (SC/001/2026-27): material sent out of a store to the vendor of an authorized Subcontract P.O.,
/// each line for one P.O. line (the processed item that comes back on a GRN). Draft → Submitted (stock out through
/// <c>IStockPosting</c> at the store's valuation rate) → Cancelled (the ledger rows are reversed; refused once goods have
/// been received back against the line's P.O. line). The material's value is added to the processed item's rate on the
/// Store Credit Note: P.O. line rate + material sent for that line / ordered quantity.
/// </summary>
public class SubcontractChallan : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Number { get; set; } = default!;
    public Guid PurchaseOrderId { get; set; }
    public PurchaseOrder? PurchaseOrder { get; set; }
    public Guid VendorId { get; set; }
    public Vendor? Vendor { get; set; }
    /// <summary>The store the material leaves from.</summary>
    public Guid StoreId { get; set; }
    public Store? Store { get; set; }
    public DateOnly ChallanDate { get; set; }
    public string? VehicleNo { get; set; }
    public string? Remarks { get; set; }
    public string Status { get; set; } = DocStatus.Draft;
    /// <summary>Value of the material sent (set on submit from the valuation rates).</summary>
    public decimal TotalValue { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SubmittedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public List<SubcontractChallanLine> Lines { get; set; } = [];
}

public class SubcontractChallanLine : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid SubcontractChallanId { get; set; }
    public int LineNo { get; set; }
    /// <summary>The P.O. line (processed item) this material is sent for.</summary>
    public Guid PurchaseOrderLineId { get; set; }
    /// <summary>The material sent.</summary>
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    public int Quantity { get; set; }
    /// <summary>Valuation rate the material left at (0 while a draft).</summary>
    public decimal Rate { get; set; }
    public decimal Amount { get; set; }
    public string? Remarks { get; set; }
}
