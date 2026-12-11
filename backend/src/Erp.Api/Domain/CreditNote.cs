namespace Erp.Api.Domain;

public static class CreditNoteKind
{
    /// <summary>The customer sends goods back: lines are issued invoice lines, quantity ≤ invoiced − returned; stock comes back in.</summary>
    public const string SalesReturn = "Sales Return";
    /// <summary>The customer was billed too much (price correction, discount after the fact): rate = the difference per unit; no stock moves.</summary>
    public const string RateDifference = "Rate Difference";
    public static readonly string[] All = [SalesReturn, RateDifference];
}

/// <summary>
/// Credit Note (CN/001/2026-27, ROADMAP.md Phase 2): what we owe the customer back on issued sales invoices, the sales-side
/// mirror of <see cref="DebitNote"/>. Draft → Submitted → Cancelled. A <see cref="CreditNoteKind.SalesReturn"/> note brings
/// the goods back into <see cref="StoreId"/> at the invoice line's cost rate (so the stock value round-trips) and raises
/// <c>sales_invoice_lines.returned_qty</c>; both kinds raise <c>credited_amount</c> (≤ the line's taxable amount). Customer
/// P.O. quantities don't change: the order was delivered and billed, a return is a separate event.
/// </summary>
public class CreditNote : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Number { get; set; } = default!;
    public string Kind { get; set; } = CreditNoteKind.SalesReturn;
    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public DateOnly NoteDate { get; set; }
    /// <summary>Sales Return: the store the goods come back into.</summary>
    public Guid? StoreId { get; set; }
    public Store? Store { get; set; }
    /// <summary>Why the customer is credited (printed on the note).</summary>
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
    public List<CreditNoteLine> Lines { get; set; } = [];
}

public class CreditNoteLine : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid CreditNoteId { get; set; }
    public int LineNo { get; set; }
    public Guid SalesInvoiceLineId { get; set; }
    public Guid SalesInvoiceId { get; set; }
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    public int Quantity { get; set; }
    /// <summary>Sales Return: the rate credited per unit (at most the invoice's). Rate Difference: the difference per unit.</summary>
    public decimal Rate { get; set; }
    /// <summary>The invoice line's discount (Sales Return) or 0 (Rate Difference).</summary>
    public decimal DiscountPercent { get; set; }
    public decimal TaxRate { get; set; }
    public decimal Amount { get; set; }
    public decimal TaxAmount { get; set; }
    /// <summary>Sales Return: the valuation rate the goods come back in at (the invoice line's cost rate).</summary>
    public decimal CostRate { get; set; }
}
