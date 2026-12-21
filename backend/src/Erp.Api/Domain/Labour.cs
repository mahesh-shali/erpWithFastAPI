namespace Erp.Api.Domain;

/// <summary>Status of a Labour Work Order: <see cref="DocStatus"/> plus Completed (everything received has gone back).</summary>
public static class LabourStatus
{
    public const string Draft = DocStatus.Draft;
    /// <summary>The material has been received (shown "Received").</summary>
    public const string Submitted = DocStatus.Submitted;
    public const string Completed = "Completed";
    public const string Cancelled = DocStatus.Cancelled;
    public static readonly string[] All = [Draft, Submitted, Completed, Cancelled];
}

/// <summary>
/// Labour Work Order, the description's "GRN cum DC" (LW/001/2026-27, ROADMAP.md Phase 2): material a customer sends us for job
/// work, received against the customer's own delivery challan, with the process to do and the labour charge per unit.
/// Draft → Submitted ("Received") → Completed (all returned on Labour Delivery Challans) / Cancelled (nothing returned).
/// <para>
/// The material stays the customer's, so it is <b>not</b> posted to the stock ledger: zero-value receipts would pull down the
/// moving-average rate of our own stock of the same item. What is held is tracked here (received − returned, in
/// <see cref="StoreId"/>), which replaces the description's separate labour Store Credit Note.
/// </para>
/// </summary>
public class LabourWorkOrder : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Number { get; set; } = default!;
    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public DateOnly ReceivedDate { get; set; }
    /// <summary>The customer's delivery challan the material came with.</summary>
    public string CustomerDcNo { get; set; } = default!;
    public DateOnly? CustomerDcDate { get; set; }
    /// <summary>The customer's order for the job work, if any.</summary>
    public string? CustomerPoRef { get; set; }
    /// <summary>Where the customer's material is kept while we work on it.</summary>
    public Guid StoreId { get; set; }
    public Store? Store { get; set; }
    public string? Remarks { get; set; }
    public string Status { get; set; } = LabourStatus.Draft;
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SubmittedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public List<LabourWorkOrderLine> Lines { get; set; } = [];
}

public class LabourWorkOrderLine : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid LabourWorkOrderId { get; set; }
    public int LineNo { get; set; }
    /// <summary>The customer's item (in our item master, so it can be named, counted and printed).</summary>
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    /// <summary>The work to do, e.g. "Turning and threading as per drawing".</summary>
    public string Process { get; set; } = default!;
    public int Quantity { get; set; }
    /// <summary>Labour charge per unit, billed on the Labour Invoice.</summary>
    public decimal Rate { get; set; }
    public decimal TaxRate { get; set; }
    /// <summary>SAC of the job-work service (e.g. 998898), printed on the invoice.</summary>
    public string? SacCode { get; set; }
    /// <summary>Sent back on submitted Labour Delivery Challans.</summary>
    public int ReturnedQty { get; set; }
}

/// <summary>
/// Labour Delivery Challan (LDC/001/2026-27): the worked material going back to the customer, against one Labour Work Order.
/// Draft → Submitted (raises the order lines' returned_qty; the order completes when all is back) → Cancelled (refused while a
/// live Labour Invoice bills it). No stock moves (see <see cref="LabourWorkOrder"/>).
/// </summary>
public class LabourChallan : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Number { get; set; } = default!;
    public Guid LabourWorkOrderId { get; set; }
    public LabourWorkOrder? LabourWorkOrder { get; set; }
    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public DateOnly ChallanDate { get; set; }
    public string? VehicleNo { get; set; }
    public string? Remarks { get; set; }
    public string Status { get; set; } = DocStatus.Draft;
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SubmittedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public List<LabourChallanLine> Lines { get; set; } = [];
}

public class LabourChallanLine : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid LabourChallanId { get; set; }
    public int LineNo { get; set; }
    public Guid LabourWorkOrderLineId { get; set; }
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    public int Quantity { get; set; }
    /// <summary>Billed on submitted Labour Invoices.</summary>
    public int InvoicedQty { get; set; }
}

/// <summary>
/// Labour Invoice (LI/001/2026-27): the labour charge for material returned on one submitted Labour Delivery Challan, at the
/// order line's rate and GST (editable on the draft). Draft → Submitted ("Issued"; billing details copied again) → Cancelled.
/// Submit raises the challan lines' invoiced_qty under the challan lock. A service: no stock, no material value.
/// </summary>
public class LabourInvoice : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Number { get; set; } = default!;
    public Guid LabourChallanId { get; set; }
    public LabourChallan? LabourChallan { get; set; }
    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public DateOnly InvoiceDate { get; set; }
    public DateOnly DueDate { get; set; }
    public string BillingName { get; set; } = default!;
    public string? BillingAddress { get; set; }
    public string? BillingTaxId { get; set; }
    public string? BillingState { get; set; }
    /// <summary>Customer's country, copied with the state: it decides whether the state is read as an Indian one.</summary>
    public string? BillingCountry { get; set; }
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
    public List<LabourInvoiceLine> Lines { get; set; } = [];
}

public class LabourInvoiceLine : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid LabourInvoiceId { get; set; }
    public int LineNo { get; set; }
    public Guid LabourChallanLineId { get; set; }
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    public string Process { get; set; } = default!;
    public string? SacCode { get; set; }
    public int Quantity { get; set; }
    public decimal Rate { get; set; }
    public decimal TaxRate { get; set; }
    public decimal Amount { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal Total { get; set; }
}
