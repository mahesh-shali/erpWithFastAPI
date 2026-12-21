namespace Erp.Api.Domain;

public static class BankAccountType
{
    public const string Bank = "Bank";
    public const string Cash = "Cash";
    public static readonly string[] All = [Bank, Cash];
}

/// <summary>Where money is kept: a bank account or a cash box. Its balance is never stored: opening balance + transactions.</summary>
public class BankAccount : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Name { get; set; } = default!;
    public string AccountType { get; set; } = BankAccountType.Bank;
    public string? BankName { get; set; }
    public string? AccountNo { get; set; }
    public string? Ifsc { get; set; }
    /// <summary>Balance at the start of <see cref="OpeningDate"/>; nothing can be recorded before that date.</summary>
    public decimal OpeningBalance { get; set; }
    public DateOnly OpeningDate { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public static class BankTransactionKind
{
    /// <summary>Money in: from a customer (against invoices, or an advance) or other income.</summary>
    public const string Receipt = "Receipt";
    /// <summary>Money out: to a vendor (against bills, or an advance) or a direct expense.</summary>
    public const string Payment = "Payment";
    /// <summary>Between two of our own accounts.</summary>
    public const string Transfer = "Transfer";
    public static readonly string[] All = [Receipt, Payment, Transfer];
}

public static class PaymentMode
{
    public static readonly string[] All = ["NEFT", "RTGS", "IMPS", "UPI", "Cheque", "Card", "Cash", "Auto debit"];
}

/// <summary>
/// A receipt, payment or transfer. It records money that moved; the ERP never moves money itself. There is no draft: it counts
/// from the moment it is saved (<see cref="DocStatus.Submitted"/>) until it is cancelled, and its amount never changes.
/// </summary>
public class BankTransaction : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Number { get; set; } = default!;
    public string Kind { get; set; } = default!;
    public DateOnly Date { get; set; }
    /// <summary>Transfers: the account the money leaves.</summary>
    public Guid BankAccountId { get; set; }
    public BankAccount? BankAccount { get; set; }
    public Guid? ToAccountId { get; set; }
    public BankAccount? ToAccount { get; set; }
    public Guid? CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public Guid? VendorId { get; set; }
    public Vendor? Vendor { get; set; }
    /// <summary>Other income / direct expense (no customer or vendor): what it was for, e.g. "Bank charges".</summary>
    public string? Head { get; set; }
    /// <summary>Other income / direct expense: who it was from / to, if worth noting.</summary>
    public string? PartyName { get; set; }
    public string Mode { get; set; } = default!;
    /// <summary>UTR, cheque or UPI reference.</summary>
    public string? Reference { get; set; }
    public decimal Amount { get; set; }
    public string? Remarks { get; set; }
    public string Status { get; set; } = DocStatus.Submitted;
    /// <summary>The date it shows on the bank's statement (null = not seen there yet). Transfers are ticked off per account.</summary>
    public DateOnly? ClearedOn { get; set; }
    public DateOnly? ToClearedOn { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CancelledAt { get; set; }
    public List<BankAllocation> Allocations { get; set; } = [];
}

/// <summary>The documents money is settled against; the strings are used in the API.</summary>
public static class SettlementKind
{
    public const string SalesInvoice = "sales-invoice";
    public const string LabourInvoice = "labour-invoice";
    public const string PurchaseBill = "purchase-bill";
    public const string ExpenseBill = "expense-bill";

    /// <summary>What a receipt / a payment can settle.</summary>
    public static string[] For(string transactionKind) => transactionKind switch
    {
        BankTransactionKind.Receipt => [SalesInvoice, LabourInvoice],
        BankTransactionKind.Payment => [PurchaseBill, ExpenseBill],
        _ => [],
    };
}

/// <summary>
/// Part of a receipt or payment set against one document (exactly one of the four ids). What is not allocated is an advance.
/// What a document still owes is always worked out from these rows and the credit / debit notes, never stored on it.
/// </summary>
public class BankAllocation : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid BankTransactionId { get; set; }
    public BankTransaction? BankTransaction { get; set; }
    public Guid? SalesInvoiceId { get; set; }
    public Guid? LabourInvoiceId { get; set; }
    public Guid? PurchaseBillId { get; set; }
    public Guid? ExpenseBillId { get; set; }
    /// <summary>Money of this transaction.</summary>
    public decimal Amount { get; set; }
    /// <summary>Settled without money: TDS withheld, bank charges cut by the payer, a small difference written off.</summary>
    public decimal Deduction { get; set; }
}

/// <summary>
/// A vendor's bill for a service or expense (rent, electricity, transport, repairs): no purchase order, GRN or stock. Paid with
/// a Payment like a purchase bill. Counts from saving until cancelled.
/// </summary>
public class ExpenseBill : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Number { get; set; } = default!;
    public Guid VendorId { get; set; }
    public Vendor? Vendor { get; set; }
    /// <summary>Vendor's state and country, copied on save and on submit: they decide CGST + SGST or IGST, so a later edit of the vendor can't change it.</summary>
    public string? VendorState { get; set; }
    public string? VendorCountry { get; set; }
    /// <summary>What the expense is, e.g. "Rent".</summary>
    public string Head { get; set; } = default!;
    /// <summary>Our booking date (sets the financial year of the number).</summary>
    public DateOnly BillDate { get; set; }
    public string VendorBillNo { get; set; } = default!;
    public DateOnly VendorBillDate { get; set; }
    public DateOnly DueDate { get; set; }
    public string? Remarks { get; set; }
    public string Status { get; set; } = DocStatus.Submitted;
    public decimal SubTotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal RoundOff { get; set; }
    public decimal GrandTotal { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CancelledAt { get; set; }
    public List<ExpenseBillLine> Lines { get; set; } = [];
}

public class ExpenseBillLine : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid ExpenseBillId { get; set; }
    public int LineNo { get; set; }
    public string Description { get; set; } = default!;
    public string? SacCode { get; set; }
    public decimal Amount { get; set; }
    public decimal TaxRate { get; set; }
    public decimal TaxAmount { get; set; }
}
