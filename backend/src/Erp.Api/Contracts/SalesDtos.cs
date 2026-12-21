using System.ComponentModel.DataAnnotations;

namespace Erp.Api.Contracts;

// ---------- Company (Settings > Company; printed on invoices) ----------
public record CompanyDto(string Name, string? Address, string? State, string? Phone, string? Email, string? TaxId,
    string? City = null, string? PostalCode = null);
public record UpdateCompanyRequest(
    [Required, MaxLength(200)] string Name,
    [MaxLength(500)] string? Address,
    [MaxLength(100)] string? State,
    [MaxLength(30)] string? Phone,
    [EmailAddress, MaxLength(320)] string? Email,
    [MaxLength(20)] string? TaxId,
    [MaxLength(50)] string? City = null,
    [RegularExpression(@"^([1-9]\d{5})?$", ErrorMessage = "PIN code has 6 digits.")] string? PostalCode = null);

// ---------- Sales quotations ----------
/// <param name="TaxRate">Null = the item's GST rate.</param>
public record QuotationLineRequest([Required] Guid ProductId, [Range(1, 1_000_000)] int Quantity,
    [Range(0, 10_000_000)] decimal Rate, [Range(0, 100)] decimal? TaxRate = null);
public record UpsertQuotationRequest(
    [Required] Guid CustomerId,
    DateOnly? QuoteDate,
    DateOnly? ValidUntil,
    [MaxLength(50)] string? EnquiryRef,
    [MaxLength(200)] string? PaymentTerms,
    [MaxLength(200)] string? DeliveryTerms,
    [MaxLength(500)] string? Remarks,
    [Required, MinLength(1)] List<QuotationLineRequest> Lines,
    Guid? EnquiryId = null);
public record MarkQuotationLostRequest([Required, MinLength(3), MaxLength(500)] string Reason);
public record QuotationLineDto(Guid Id, int LineNo, Guid ProductId, string Sku, string ProductName, string? Uom, string? HsnCode,
    int Quantity, decimal Rate, decimal TaxRate, decimal Amount, decimal TaxAmount);
/// <param name="IsExpired">Still open and past ValidUntil.</param>
/// <param name="CustomerPos">Customer P.O.s made from it (live and cancelled).</param>
public record QuotationDto(Guid Id, string Number, Guid CustomerId, string CustomerName, DateOnly QuoteDate, DateOnly? ValidUntil,
    string? EnquiryRef, string? PaymentTerms, string? DeliveryTerms, string? Remarks, string Status, string? LostReason,
    string ApprovalStatus, string? ApprovedBy, DateTime? ApprovedAt, string? ApprovalRemarks, decimal SubTotal, decimal TaxTotal,
    decimal GrandTotal, bool IsExpired, string? CreatedBy, DateTime CreatedAt, DateTime? ClosedAt, IReadOnlyList<QuotationLineDto> Lines,
    IReadOnlyList<DocumentLinkDto> CustomerPos, Guid? EnquiryId = null, string? EnquiryNumber = null);
public record QuotationSummaryDto(Guid Id, string Number, string CustomerName, DateOnly QuoteDate, DateOnly? ValidUntil, string? EnquiryRef,
    string Status, string ApprovalStatus, bool IsExpired, int LineCount, decimal GrandTotal, DateTime CreatedAt);

// ---------- Customer P.O. ----------
/// <param name="TaxRate">Null = the item's GST rate.</param>
/// <param name="LineId">On an amendment of a confirmed P.O.: the existing line this is (null = a new line). Ignored on drafts.</param>
public record CustomerPoLineRequest([Required] Guid ProductId, [Range(1, 1_000_000)] int Quantity,
    [Range(0, 10_000_000)] decimal Rate, [Range(0, 100)] decimal? TaxRate = null, Guid? LineId = null);
public record UpsertCustomerPoRequest(
    [Required] Guid CustomerId,
    [Required, MaxLength(50)] string CustomerPoNo,
    DateOnly? PoDate,
    DateOnly? DeliveryDate,
    [MaxLength(500)] string? Remarks,
    [Required, MinLength(1)] List<CustomerPoLineRequest> Lines,
    Guid? QuotationId = null,
    [MaxLength(500)] string? AmendmentReason = null);

/// <param name="ToProduce">Ordered − produced (never below 0).</param>
/// <param name="ToInvoice">Ordered − invoiced.</param>
public record CustomerPoLineDto(Guid Id, int LineNo, Guid ProductId, string Sku, string ProductName, string? Uom, string? HsnCode,
    int Quantity, decimal Rate, decimal TaxRate, decimal Amount, decimal TaxAmount,
    int ProducedQty, int InvoicedQty, int ToProduce, int ToInvoice, int InStock, int DispatchedQty = 0, int ToDispatch = 0,
    bool HasDocuments = false);
/// <param name="ApprovalStatus">Pending / Authorized / Rejected (Planning › Authorisation); authorizing confirms the P.O.</param>
public record CustomerPoDto(Guid Id, string Number, Guid CustomerId, string CustomerName, string CustomerPoNo,
    DateOnly PoDate, DateOnly? DeliveryDate, string Status, string ApprovalStatus, string? ApprovedBy, DateTime? ApprovedAt,
    string? ApprovalRemarks, string? Remarks,
    decimal SubTotal, decimal TaxTotal, decimal GrandTotal,
    DateTime CreatedAt, DateTime? ConfirmedAt, DateTime? CompletedAt, DateTime? CancelledAt,
    IReadOnlyList<CustomerPoLineDto> Lines,
    IReadOnlyList<DocumentLinkDto> WorkOrders, IReadOnlyList<DocumentLinkDto> Invoices,
    Guid? QuotationId = null, string? QuotationNumber = null, IReadOnlyList<DocumentLinkDto>? DeliveryChallans = null,
    ChecklistResultDto? ContractReview = null, ChecklistResultDto? RiskAnalysis = null, IReadOnlyList<DocumentLinkDto>? ProformaInvoices = null,
    int AmendmentNo = 0, IReadOnlyList<CustomerPoAmendmentDto>? Amendments = null);

/// <summary>A version of a Customer P.O. as it stood (kept on each amendment for the version it replaced).</summary>
public record CustomerPoVersionDto(string CustomerPoNo, DateOnly PoDate, DateOnly? DeliveryDate, string? Remarks,
    decimal SubTotal, decimal TaxTotal, decimal GrandTotal, IReadOnlyList<CustomerPoVersionLineDto> Lines);
public record CustomerPoVersionLineDto(int LineNo, Guid ProductId, string Sku, string ProductName, int Quantity, decimal Rate,
    decimal TaxRate, decimal Amount, decimal TaxAmount);
/// <param name="Before">The version this amendment replaced.</param>
/// <param name="After">The version it made: the next amendment's Before, or the P.O. as it is now for the latest one.</param>
public record CustomerPoAmendmentDto(Guid Id, int AmendmentNo, string Reason, string Status, string? CreatedBy, DateTime CreatedAt,
    string? DecidedBy, DateTime? DecidedAt, string? DecisionRemarks, CustomerPoVersionDto Before, CustomerPoVersionDto After);
/// <param name="Progress">Invoiced quantity / ordered quantity, 0..1.</param>
public record CustomerPoSummaryDto(Guid Id, string Number, string CustomerName, string CustomerPoNo, DateOnly PoDate,
    DateOnly? DeliveryDate, string Status, string ApprovalStatus, int LineCount, decimal GrandTotal, int OrderedQty, int ProducedQty,
    int InvoicedQty, DateTime CreatedAt, string? ContractReview = null, string? RiskLevel = null, int AmendmentNo = 0);
/// <summary>A related document shown on another (e.g. a P.O.'s work orders and invoices).</summary>
public record DocumentLinkDto(Guid Id, string Number, string Status, DateOnly Date, decimal Amount, string? Detail = null);

// ---------- Work orders (production) ----------
public record WorkOrderMaterialRequest([Required] Guid ProductId, [Range(1, 1_000_000)] int Quantity);
/// <param name="CustomerPoLineId">The P.O. line being produced (its item is used), or null to produce for stock.</param>
/// <param name="MaterialStoreId">Null = same as <paramref name="StoreId"/>.</param>
public record UpsertWorkOrderRequest(
    Guid? CustomerPoLineId,
    Guid? ProductId,
    [Range(1, 1_000_000)] int Quantity,
    [Required] Guid StoreId,
    Guid? MaterialStoreId,
    DateOnly? PostingDate,
    [Range(0, 100_000_000)] decimal OtherCost,
    [MaxLength(500)] string? Remarks,
    List<WorkOrderMaterialRequest>? Materials);
public record WorkOrderMaterialDto(Guid ProductId, string Sku, string ProductName, string? Uom, int Quantity, decimal Rate, decimal Amount,
    int InStock);
public record WorkOrderDto(Guid Id, string Number, string Status, DateOnly PostingDate,
    Guid? CustomerPoId, string? CustomerPoNumber, string? CustomerName, Guid? CustomerPoLineId,
    Guid ProductId, string Sku, string ProductName, string? Uom, int Quantity,
    Guid StoreId, string Store, Guid MaterialStoreId, string MaterialStore,
    decimal OtherCost, decimal MaterialCost, decimal UnitCost, decimal TotalCost, string? Remarks,
    DateTime CreatedAt, DateTime? SubmittedAt, DateTime? CancelledAt, IReadOnlyList<WorkOrderMaterialDto> Materials);
public record WorkOrderSummaryDto(Guid Id, string Number, string Status, DateOnly PostingDate, string? CustomerPoNumber,
    string? CustomerName, string Sku, string ProductName, int Quantity, string Store, decimal TotalCost, DateTime CreatedAt);

// ---------- Sales invoices ----------
/// <param name="CustomerPoLineId">The P.O. line being invoiced (its item is used), or null for an item not on a P.O.</param>
/// <param name="TaxRate">Null = the P.O. line's rate, else the item's GST rate.</param>
/// <param name="DeliveryChallanLineId">On an invoice made from a delivery challan: the challan line billed (its P.O. line is used).</param>
public record SalesInvoiceLineRequest(Guid? CustomerPoLineId, Guid? ProductId, [Range(1, 1_000_000)] int Quantity,
    [Range(0, 10_000_000)] decimal Rate, [Range(0, 100)] decimal DiscountPercent = 0, [Range(0, 100)] decimal? TaxRate = null,
    Guid? DeliveryChallanLineId = null, [Range(0, 10_000_000)] decimal? ForeignRate = null);
/// <summary>Makes the invoice an export invoice (null = domestic).</summary>
/// <param name="ExchangeRate">Rupees per unit; null = the currency's rate on the invoice date (Master › General › Currencies).</param>
/// <param name="TaxMode">LUT (zero-rated, no IGST) or IGST (paid at the line rates).</param>
public record ExportDetailsRequest([Required, StringLength(3, MinimumLength = 3)] string CurrencyCode,
    [Range(0.0001, 1_000_000)] decimal? ExchangeRate, [Required, MaxLength(10)] string TaxMode,
    [MaxLength(100)] string? PortOfLoading = null, [MaxLength(100)] string? PortOfDischarge = null,
    [MaxLength(100)] string? DestinationCountry = null, [MaxLength(30)] string? ShippingBillNo = null, DateOnly? ShippingBillDate = null);
/// <param name="ForeignTaxable">Taxable value in the invoice's currency (quantity × foreign rate less discounts).</param>
/// <param name="ForeignTotal">The rupee grand total in the invoice's currency.</param>
public record ExportDetailsDto(string CurrencyCode, decimal ExchangeRate, string TaxMode, string? PortOfLoading, string? PortOfDischarge,
    string? DestinationCountry, string? ShippingBillNo, DateOnly? ShippingBillDate, decimal ForeignTaxable, decimal ForeignTotal);
/// <param name="CustomerPoId">Invoice against this P.O. (its customer is used); lines must then be its lines.</param>
/// <param name="DueDate">Null = invoice date + the customer's payment terms.</param>
/// <param name="DeliveryChallanId">Invoice goods already dispatched on this submitted challan: no stock moves (the challan moved
/// it), its P.O. and store are used, and every line must be one of its lines.</param>
public record UpsertSalesInvoiceRequest(
    Guid? CustomerId,
    Guid? CustomerPoId,
    DateOnly? InvoiceDate,
    DateOnly? DueDate,
    [Required] Guid StoreId,
    [MaxLength(800)] string? ShippingAddress,
    [MaxLength(500)] string? Remarks,
    [Required, MinLength(1)] List<SalesInvoiceLineRequest> Lines,
    Guid? DeliveryChallanId = null, ExportDetailsRequest? Export = null);
public record SalesInvoiceLineDto(int LineNo, Guid ProductId, string Sku, string ProductName, string? Uom, string? HsnCode,
    Guid? CustomerPoLineId, int Quantity, decimal Rate, decimal DiscountPercent, decimal Amount, decimal TaxRate,
    decimal TaxAmount, decimal Total, decimal CostRate, int InStock, Guid? DeliveryChallanLineId = null, decimal? ForeignRate = null,
    Guid? Id = null, int ReturnedQty = 0, decimal CreditedAmount = 0);
/// <summary>A tax-rate row of the invoice's tax summary (CGST + SGST = half each within the state, IGST otherwise).</summary>
public record TaxSummaryRow(decimal TaxRate, decimal Taxable, decimal Tax);
public record SalesInvoiceDto(Guid Id, string Number, string Status, DateOnly InvoiceDate, DateOnly DueDate,
    Guid CustomerId, string CustomerName, Guid? CustomerPoId, string? CustomerPoNumber, string? CustomerPoRef,
    Guid StoreId, string Store, string BillingName, string? BillingAddress, string? BillingTaxId, string? BillingState,
    string? ShippingAddress, string? Remarks,
    decimal SubTotal, decimal DiscountTotal, decimal TaxTotal, decimal RoundOff, decimal GrandTotal, decimal CostOfGoods,
    bool InterState, string AmountInWords, IReadOnlyList<TaxSummaryRow> TaxSummary,
    DateTime CreatedAt, DateTime? SubmittedAt, DateTime? CancelledAt, IReadOnlyList<SalesInvoiceLineDto> Lines,
    Guid? DeliveryChallanId = null, string? DeliveryChallanNumber = null, string InvoiceType = "Domestic", ExportDetailsDto? Export = null,
    IReadOnlyList<DocumentLinkDto>? CreditNotes = null);
public record SalesInvoiceSummaryDto(Guid Id, string Number, string Status, DateOnly InvoiceDate, DateOnly DueDate,
    string CustomerName, string? CustomerPoNumber, int LineCount, decimal GrandTotal, DateTime CreatedAt,
    string InvoiceType = "Domestic", string? CurrencyCode = null);
/// <summary>
/// Everything the invoice print screen needs in one call. Template = the chosen print format, already rendered and
/// sanitized (null = the built-in layout). TemplateWarning explains a fall-back to the built-in layout.
/// Formats = what the screen's format picker offers (built-in first).
/// </summary>
public record InvoicePrintDto(CompanyDto Company, SalesInvoiceDto Invoice, RenderedTemplateDto? Template = null,
    string? TemplateWarning = null, IReadOnlyList<PrintFormatDto>? Formats = null,
    GstDocumentDto? EInvoice = null, GstDocumentDto? EWayBill = null);

/// <summary>
/// A Customer P.O. or Work Order print: always rendered on the server (the built-in layout is the starter template).
/// </summary>
public record DocumentPrintDto(string PageKey, Guid DocumentId, string Number, string Title, RenderedTemplateDto Template,
    IReadOnlyList<PrintFormatDto> Formats, string? TemplateWarning = null);

/// <summary>A choice in a print screen's format picker. Id null = the built-in layout.</summary>
/// <param name="IsDefault">What the page prints with unless the user picks another.</param>
/// <param name="IsIssuedWith">The (possibly older) version an issued document froze.</param>
public record PrintFormatDto(Guid? Id, string Name, int Version, bool IsDefault, bool IsIssuedWith = false);

/// <summary>Customer details printed on a Customer P.O.</summary>
public record PrintPartyDto(string Name, string? Address, string? TaxId, string? State, string? Phone, string? Email);

// ---------- Print templates (Settings › Print templates) ----------
/// <param name="Html">Sanitized HTML for a shadow root; <paramref name="Css"/> goes into a constructed stylesheet.</param>
public record RenderedTemplateDto(Guid? TemplateId, string Name, int Version, string Html, string Css);
public record PrintTemplateSummaryDto(Guid Id, Guid FamilyId, string PageKey, string Name, int Version, bool IsDefault,
    bool IsArchived, DateTime CreatedAt);
public record PrintTemplateDto(Guid Id, Guid FamilyId, string PageKey, string Name, int Version, bool IsDefault,
    bool IsArchived, DateTime CreatedAt, string Body);
public record CreatePrintTemplateRequest(
    [Required, MaxLength(64)] string PageKey,
    [Required, MaxLength(100)] string Name,
    [Required, MaxLength(200_000)] string Body,
    bool MakeDefault = false);
public record UpdatePrintTemplateRequest([Required, MaxLength(100)] string Name, [Required, MaxLength(200_000)] string Body);
/// <param name="DocumentId">Preview with this document of the signed-in organization (an invoice, P.O. or work order of
/// <paramref name="PageKey"/>); null = sample data.</param>
public record PreviewPrintTemplateRequest([Required, MaxLength(64)] string PageKey, [Required, MaxLength(200_000)] string Body,
    Guid? DocumentId = null);
public record PrintTemplateStarterDto(string PageKey, string Body);

/// <summary>
/// The Organization › Module › Group › Page tree of the print templates screen. Organizations = the signed-in one, or
/// every organization for a platform admin. Pages are the whole menu; Printable marks those that have print formats.
/// </summary>
public record PrintSetupDto(bool IsPlatformAdmin, Guid CurrentOrganizationId, IReadOnlyList<PrintOrganizationDto> Organizations,
    IReadOnlyList<PrintModuleDto> Modules);
public record PrintOrganizationDto(Guid Id, string Name);
public record PrintModuleDto(string Key, string Name, IReadOnlyList<PrintGroupDto> Groups);
public record PrintGroupDto(string Key, string Name, IReadOnlyList<PrintPageDto> Pages);
/// <param name="FormatCount">Current (not archived) formats of the selected organization.</param>
public record PrintPageDto(string Key, string Name, bool Printable, int FormatCount);

// ---------- Stock details (Inventory > Stock Position > Stock Details) ----------
/// <param name="Committed">Still to be dispatched (delivery challan or invoice) on confirmed customer P.O.s.</param>
/// <param name="InProduction">On draft work orders (planned, not yet produced).</param>
/// <param name="Available">On hand − committed (can be negative: a shortage).</param>
/// <param name="Status">OK | Reorder (available below the reorder level) | Short (available below zero).</param>
public record StockDetailsRow(Guid ProductId, string Sku, string Name, string ItemType, string? Category, string? Uom,
    int OnHand, decimal StockValue, int Committed, int InProduction, int Available, int ReorderLevel, string Status);
public record StockDetailsResult(IReadOnlyList<StockDetailsRow> Items, int Page, int PageSize, long Total);
public record StoreBalanceDto(Guid StoreId, string Store, int Quantity, decimal ValuationRate, decimal StockValue);
public record ItemCommitmentDto(Guid CustomerPoId, string Number, string CustomerName, DateOnly? DeliveryDate,
    int Ordered, int Produced, int Invoiced, int Pending);
public record StockItemDetailsDto(ProductDto Item, StockDetailsRow Summary, IReadOnlyList<StoreBalanceDto> Stores,
    IReadOnlyList<ItemCommitmentDto> Commitments, IReadOnlyList<DocumentLinkDto> OpenWorkOrders,
    IReadOnlyList<StockLedgerRow> RecentMovements);

// ---------- Delivery challans (goods leave against a confirmed P.O.; the invoice follows) ----------
public record DeliveryChallanLineRequest([Required] Guid CustomerPoLineId, [Range(1, 1_000_000)] int Quantity);
public record UpsertDeliveryChallanRequest(
    [Required] Guid CustomerPoId,
    [Required] Guid StoreId,
    DateOnly? ChallanDate,
    [MaxLength(30)] string? VehicleNo,
    [MaxLength(100)] string? Transporter,
    [MaxLength(800)] string? ShippingAddress,
    [MaxLength(500)] string? Remarks,
    [Required, MinLength(1)] List<DeliveryChallanLineRequest> Lines);
/// <param name="InStore">Quantity of the item in the challan's store now.</param>
/// <param name="CostRate">Valuation rate the goods left at (0 on a draft).</param>
/// <param name="Rate">The P.O. line's selling rate (what the invoice bills).</param>
public record DeliveryChallanLineDto(Guid Id, int LineNo, Guid CustomerPoLineId, Guid ProductId, string Sku, string ProductName,
    string? Uom, string? HsnCode, int Quantity, int InStore, decimal CostRate, int InvoicedQty, int ToInvoice, decimal Rate,
    decimal TaxRate);
public record DeliveryChallanDto(Guid Id, string Number, string Status, Guid CustomerPoId, string PoNumber, string CustomerPoRef,
    Guid CustomerId, string CustomerName, Guid StoreId, string StoreName, DateOnly ChallanDate, string? VehicleNo,
    string? Transporter, string? ShippingAddress, string? Remarks, int TotalQty, int ToInvoice, decimal TotalValue,
    string? CreatedBy, DateTime CreatedAt, DateTime? SubmittedAt, DateTime? CancelledAt,
    IReadOnlyList<DeliveryChallanLineDto> Lines, IReadOnlyList<DocumentLinkDto> Invoices);
public record DeliveryChallanSummaryDto(Guid Id, string Number, string Status, DateOnly ChallanDate, string PoNumber,
    string CustomerName, string StoreName, int TotalQty, int ToInvoice, decimal TotalValue, DateTime CreatedAt);
