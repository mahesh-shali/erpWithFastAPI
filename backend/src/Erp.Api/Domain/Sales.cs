namespace Erp.Api.Domain;

// Sales flow (make-to-order):
//
//   Quotation (QT/001/2026-27)  Open (approval Pending -> Authorized | Rejected) -> Won (a Customer P.O. made from it) | Lost
//   Customer P.O. (CPO-00001)  Draft -> Confirmed -> Completed (all lines invoiced) | Cancelled
//     ├─ Work Order (WO-00001)  Draft -> Submitted -> Cancelled
//     │     submit: raw materials out of the material store, the finished item into the output store,
//     │             valued at (materials consumed + other cost) / quantity; P.O. line produced_qty goes up
//     ├─ Delivery Challan (DC/001/2026-27)  Draft -> Submitted -> Cancelled
//     │     submit: the goods leave the store; P.O. line dispatched_qty goes up; later invoiced without moving stock
//     └─ Sales Invoice (SI-00001)  Draft -> Submitted -> Cancelled
//           submit: the items go out of the store at the moving-average rate; P.O. line invoiced_qty goes up
//
// Every stock movement goes through IStockPosting.PostAsync and is reversed on cancel (like Stock Entries).

public static class CustomerPoStatus
{
    public const string Draft = "Draft";
    /// <summary>Accepted: work orders and invoices can be made against it.</summary>
    public const string Confirmed = "Confirmed";
    /// <summary>Every line fully invoiced (set automatically; an invoice cancel re-opens it).</summary>
    public const string Completed = "Completed";
    public const string Cancelled = "Cancelled";
    public static readonly string[] All = [Draft, Confirmed, Completed, Cancelled];
}

/// <summary>A purchase order received from a customer (our sales order). Numbered CPO-00001 per organization.</summary>
public class CustomerPo : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Number { get; set; } = default!;
    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }
    /// <summary>The customer's own P.O. number (their reference, printed on the invoice).</summary>
    public string CustomerPoNo { get; set; } = default!;
    public DateOnly PoDate { get; set; }
    public DateOnly? DeliveryDate { get; set; }
    public string Status { get; set; } = CustomerPoStatus.Draft;
    /// <summary>
    /// Pending (a draft waiting in Planning › Authorisation) → Authorized (which confirms the P.O.) or Rejected (stays a
    /// draft; saving it again makes it Pending).
    /// </summary>
    public string ApprovalStatus { get; set; } = Domain.ApprovalStatus.Pending;
    public Guid? ApprovedByUserId { get; set; }
    /// <summary>When it was authorized or rejected.</summary>
    public DateTime? ApprovedAt { get; set; }
    /// <summary>The reason given on rejection.</summary>
    public string? ApprovalRemarks { get; set; }
    public string? Remarks { get; set; }
    public decimal SubTotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal GrandTotal { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ConfirmedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    /// <summary>The quotation this P.O. was made from (marked Won; back to Open if this draft is deleted).</summary>
    public Guid? QuotationId { get; set; }
    public SalesQuotation? Quotation { get; set; }
    /// <summary>
    /// Contract review on the confirmed P.O. (<see cref="ContractReviewResult"/>; null = not done). Its answers are
    /// <see cref="ChecklistAnswer"/> rows of kind Contract Review with this P.O.'s id.
    /// </summary>
    public string? ContractReview { get; set; }
    public string? ContractReviewRemarks { get; set; }
    public Guid? ContractReviewByUserId { get; set; }
    public DateTime? ContractReviewAt { get; set; }
    /// <summary>Risk analysis after an accepting contract review (<see cref="Domain.RiskLevel"/>; null = not done).</summary>
    public string? RiskLevel { get; set; }
    public string? RiskRemarks { get; set; }
    public Guid? RiskByUserId { get; set; }
    public DateTime? RiskAt { get; set; }
    /// <summary>
    /// 0 = as first authorized. Changing a confirmed P.O. makes amendment n + 1: <see cref="ApprovalStatus"/> goes back to
    /// Pending (the P.O. stays Confirmed) and nothing can be raised or submitted against it until the amendment is authorized.
    /// </summary>
    public int AmendmentNo { get; set; }
    public List<CustomerPoLine> Lines { get; set; } = [];
}

/// <summary>
/// One amendment of a confirmed Customer P.O.: why, by whom, the decision, and the version it replaced (<see cref="Previous"/>,
/// JSON of <c>CustomerPoVersionDto</c>), so every earlier version can be shown.
/// </summary>
public class CustomerPoAmendment : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid CustomerPoId { get; set; }
    public int AmendmentNo { get; set; }
    public string Reason { get; set; } = default!;
    /// <summary>Pending → Authorized / Rejected (a rejected one is changed and saved again, which makes it Pending).</summary>
    public string Status { get; set; } = Domain.ApprovalStatus.Pending;
    public string Previous { get; set; } = default!;
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public Guid? DecidedByUserId { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? DecisionRemarks { get; set; }
}

public class CustomerPoLine : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid CustomerPoId { get; set; }
    public int LineNo { get; set; }
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    public int Quantity { get; set; }
    public decimal Rate { get; set; }
    public decimal TaxRate { get; set; }
    /// <summary>Quantity × rate (before tax).</summary>
    public decimal Amount { get; set; }
    public decimal TaxAmount { get; set; }
    /// <summary>Sum of submitted work orders for this line (maintained by WorkOrderService).</summary>
    public int ProducedQty { get; set; }
    /// <summary>Sum of submitted invoice lines for this line (maintained by SalesInvoiceService).</summary>
    public int InvoicedQty { get; set; }
    /// <summary>
    /// Goods that have left: submitted delivery challans + invoices raised without a challan (which ship and bill at once).
    /// Always ≥ invoiced_qty. Changed only under the P.O. row lock.
    /// </summary>
    public int DispatchedQty { get; set; }
}

/// <summary>Production of one item, usually for a Customer P.O. line. Numbered WO-00001.</summary>
public class WorkOrder : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Number { get; set; } = default!;
    public Guid? CustomerPoId { get; set; }
    public CustomerPo? CustomerPo { get; set; }
    public Guid? CustomerPoLineId { get; set; }
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    public int Quantity { get; set; }
    /// <summary>Finished goods go into this store.</summary>
    public Guid StoreId { get; set; }
    public Store? Store { get; set; }
    /// <summary>Raw materials come out of this store.</summary>
    public Guid MaterialStoreId { get; set; }
    public Store? MaterialStore { get; set; }
    public DateOnly PostingDate { get; set; }
    /// <summary>Labour, machine and overhead cost added to the materials (total, not per unit).</summary>
    public decimal OtherCost { get; set; }
    public decimal MaterialCost { get; set; }
    /// <summary>Per-unit cost the finished item went into stock at (set on submit).</summary>
    public decimal UnitCost { get; set; }
    public decimal TotalCost { get; set; }
    public string Status { get; set; } = DocStatus.Draft;
    public string? Remarks { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SubmittedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public List<WorkOrderMaterial> Materials { get; set; } = [];
}

/// <summary>A raw material consumed by a work order. Rate/Amount are the valuation it left the store at.</summary>
public class WorkOrderMaterial : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid WorkOrderId { get; set; }
    public int LineNo { get; set; }
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    public int Quantity { get; set; }
    public decimal Rate { get; set; }
    public decimal Amount { get; set; }
}

/// <summary>Tax invoice to a customer. Numbered SI-00001. Customer details are copied on save, so the print never changes.</summary>
public class SalesInvoice : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Number { get; set; } = default!;
    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public Guid? CustomerPoId { get; set; }
    public CustomerPo? CustomerPo { get; set; }
    /// <summary>Invoice for goods already sent on this delivery challan: no stock moves on submit, cost from the challan.</summary>
    public Guid? DeliveryChallanId { get; set; }
    public DeliveryChallan? DeliveryChallan { get; set; }
    public DateOnly InvoiceDate { get; set; }
    public DateOnly DueDate { get; set; }
    /// <summary>The items are issued from this store.</summary>
    public Guid StoreId { get; set; }
    public Store? Store { get; set; }
    public string Status { get; set; } = DocStatus.Draft;
    public string BillingName { get; set; } = default!;
    public string? BillingAddress { get; set; }
    public string? BillingTaxId { get; set; }
    /// <summary>Customer's state: same as the company's = CGST + SGST, different = IGST.</summary>
    public string? BillingState { get; set; }
    /// <summary>Customer's country, copied with the state: it decides whether the state is read as an Indian one.</summary>
    public string? BillingCountry { get; set; }
    public string? ShippingAddress { get; set; }
    public string? Remarks { get; set; }
    public decimal SubTotal { get; set; }
    public decimal DiscountTotal { get; set; }
    public decimal TaxTotal { get; set; }
    /// <summary>Grand total rounded to the rupee; RoundOff is the difference.</summary>
    public decimal RoundOff { get; set; }
    public decimal GrandTotal { get; set; }
    /// <summary>Cost of the goods sold (valuation they left the store at), set on submit.</summary>
    public decimal CostOfGoods { get; set; }
    /// <summary>The print template version frozen when the invoice was issued (null = the built-in layout).</summary>
    public Guid? PrintTemplateId { get; set; }
    /// <summary>
    /// Domestic tax invoice, or Export: billed in <see cref="CurrencyCode"/> at <see cref="ExchangeRate"/> rupees per unit
    /// (each line's <see cref="SalesInvoiceLine.ForeignRate"/> × the exchange rate = its rupee rate; every stored amount stays in
    /// rupees), zero-rated under LUT or with IGST paid (<see cref="ExportTaxMode"/>).
    /// </summary>
    public string InvoiceType { get; set; } = Domain.InvoiceType.Domestic;
    public string? CurrencyCode { get; set; }
    public decimal? ExchangeRate { get; set; }
    public string? ExportTaxMode { get; set; }
    public string? PortOfLoading { get; set; }
    public string? PortOfDischarge { get; set; }
    public string? DestinationCountry { get; set; }
    public string? ShippingBillNo { get; set; }
    public DateOnly? ShippingBillDate { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SubmittedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public List<SalesInvoiceLine> Lines { get; set; } = [];
}

public class SalesInvoiceLine : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid SalesInvoiceId { get; set; }
    public int LineNo { get; set; }
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    public Guid? CustomerPoLineId { get; set; }
    public Guid? DeliveryChallanLineId { get; set; }
    public string? HsnCode { get; set; }
    public int Quantity { get; set; }
    public decimal Rate { get; set; }
    public decimal DiscountPercent { get; set; }
    /// <summary>Taxable value: quantity × rate less the discount.</summary>
    public decimal Amount { get; set; }
    public decimal TaxRate { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal Total { get; set; }
    /// <summary>Valuation rate the stock left at (set on submit).</summary>
    public decimal CostRate { get; set; }
    /// <summary>Export invoices: the rate in the invoice's currency (Rate = this × the exchange rate, to the paisa).</summary>
    public decimal? ForeignRate { get; set; }
    /// <summary>Quantity the customer sent back on submitted Sales Return credit notes.</summary>
    public int ReturnedQty { get; set; }
    /// <summary>Taxable amount credited back on submitted credit notes (both kinds); at most <see cref="Amount"/>.</summary>
    public decimal CreditedAmount { get; set; }
}

public static class QuotationStatus
{
    /// <summary>Being prepared, waiting for approval, or sent to the customer.</summary>
    public const string Open = "Open";
    /// <summary>A customer P.O. has been made from it.</summary>
    public const string Won = "Won";
    /// <summary>The customer went elsewhere (reason in LostReason).</summary>
    public const string Lost = "Lost";
    public static readonly string[] All = [Open, Won, Lost];
}

/// <summary>
/// Sales Quotation (QT/001/2026-27): prices offered to a customer. Editable while Open and not authorized; authorized in
/// Planning › Authorisation like purchase orders (rejected → edit → Pending again). An authorized, open quotation becomes
/// a Customer P.O. ("Won") or is marked Lost.
/// </summary>
public class SalesQuotation : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Number { get; set; } = default!;
    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public DateOnly QuoteDate { get; set; }
    public DateOnly? ValidUntil { get; set; }
    /// <summary>The customer's enquiry / RFQ reference.</summary>
    public string? EnquiryRef { get; set; }
    /// <summary>The customer enquiry it was made from (it turns Quoted).</summary>
    public Guid? EnquiryId { get; set; }
    public CustomerEnquiry? Enquiry { get; set; }
    public string? PaymentTerms { get; set; }
    public string? DeliveryTerms { get; set; }
    public string? Remarks { get; set; }
    public string Status { get; set; } = QuotationStatus.Open;
    public string? LostReason { get; set; }
    public string ApprovalStatus { get; set; } = Domain.ApprovalStatus.Pending;
    public Guid? ApprovedByUserId { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string? ApprovalRemarks { get; set; }
    public decimal SubTotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal GrandTotal { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>When it was won or lost.</summary>
    public DateTime? ClosedAt { get; set; }
    public List<SalesQuotationLine> Lines { get; set; } = [];
}

public class SalesQuotationLine : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid SalesQuotationId { get; set; }
    public int LineNo { get; set; }
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    public int Quantity { get; set; }
    public decimal Rate { get; set; }
    public decimal TaxRate { get; set; }
    /// <summary>Quantity × rate (before tax).</summary>
    public decimal Amount { get; set; }
    public decimal TaxAmount { get; set; }
}

/// <summary>
/// Delivery Challan (DC/001/2026-27): goods sent to the customer against a confirmed Customer P.O., before (or without)
/// the tax invoice. Draft → Submitted (stock out at the valuation rate; P.O. lines' dispatched_qty up) → Cancelled (stock
/// back; refused once any of it is invoiced). An invoice made from it bills the challan lines without moving stock.
/// </summary>
public class DeliveryChallan : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Number { get; set; } = default!;
    public Guid CustomerPoId { get; set; }
    public CustomerPo? CustomerPo { get; set; }
    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public Guid StoreId { get; set; }
    public Store? Store { get; set; }
    public DateOnly ChallanDate { get; set; }
    public string? VehicleNo { get; set; }
    public string? Transporter { get; set; }
    public string? ShippingAddress { get; set; }
    public string? Remarks { get; set; }
    public string Status { get; set; } = DocStatus.Draft;
    /// <summary>Value of the goods at cost (set on submit).</summary>
    public decimal TotalValue { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SubmittedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public List<DeliveryChallanLine> Lines { get; set; } = [];
}

public class DeliveryChallanLine : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid DeliveryChallanId { get; set; }
    public int LineNo { get; set; }
    public Guid CustomerPoLineId { get; set; }
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    public int Quantity { get; set; }
    /// <summary>Valuation rate the goods left at (0 while a draft); the invoice's cost rate.</summary>
    public decimal CostRate { get; set; }
    /// <summary>Invoiced on submitted invoices made from this challan (changed under the P.O. lock).</summary>
    public int InvoicedQty { get; set; }
}
