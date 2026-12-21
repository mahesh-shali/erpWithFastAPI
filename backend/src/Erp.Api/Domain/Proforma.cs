namespace Erp.Api.Domain;

/// <summary>
/// Proforma Invoice (ROADMAP.md Phase 2): a priced offer for a confirmed Customer P.O., sent so the customer can pay an advance
/// or arrange payment before goods are dispatched. Draft → Submitted ("Issued") → Cancelled (<see cref="DocStatus"/>). It is
/// not a tax invoice: it moves no stock and changes no P.O. quantities. Lines are P.O. lines at the P.O. rate and GST.
/// </summary>
public class ProformaInvoice : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Number { get; set; } = default!;
    public Guid CustomerPoId { get; set; }
    public CustomerPo? CustomerPo { get; set; }
    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public DateOnly ProformaDate { get; set; }
    public DateOnly? ValidUntil { get; set; }
    public string? PaymentTerms { get; set; }
    public string? Remarks { get; set; }
    /// <summary>Customer details copied on save and on issue, so a print never changes.</summary>
    public string BillingName { get; set; } = default!;
    public string? BillingAddress { get; set; }
    public string? BillingTaxId { get; set; }
    public string? BillingState { get; set; }
    /// <summary>Customer's country, copied with the state: it decides whether the state is read as an Indian one.</summary>
    public string? BillingCountry { get; set; }
    public decimal SubTotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal RoundOff { get; set; }
    public decimal GrandTotal { get; set; }
    /// <summary>Advance asked for, as a percentage of the grand total (0 = none), and that amount rounded to the rupee.</summary>
    public decimal AdvancePercent { get; set; }
    public decimal AdvanceAmount { get; set; }
    public string Status { get; set; } = DocStatus.Draft;
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SubmittedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public List<ProformaInvoiceLine> Lines { get; set; } = [];
}

public class ProformaInvoiceLine : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid ProformaInvoiceId { get; set; }
    public int LineNo { get; set; }
    public Guid CustomerPoLineId { get; set; }
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    public string? HsnCode { get; set; }
    public int Quantity { get; set; }
    public decimal Rate { get; set; }
    public decimal TaxRate { get; set; }
    /// <summary>Quantity × rate (taxable).</summary>
    public decimal Amount { get; set; }
    public decimal TaxAmount { get; set; }
}
