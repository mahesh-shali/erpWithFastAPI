namespace Erp.Api.Domain;

/// <summary>
/// A ledger the organization made itself (Machinery, Depreciation, Owner's capital), for journal vouchers. A receipt, payment or
/// expense bill whose typed head has the same name is booked on it too.
/// </summary>
public class LedgerAccount : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Name { get; set; } = default!;
    /// <summary>One of <see cref="LedgerGroups.ForOwn"/>: decides where the trial balance and Tally put it.</summary>
    public string LedgerGroup { get; set; } = default!;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>The groups ledgers belong to; every Tally company has them under these names.</summary>
public static class LedgerGroups
{
    /// <summary>In the order of the trial balance: what the business owes and owns.</summary>
    public static readonly string[] BalanceSheet = ["Capital Account", "Reserves & Surplus", "Loans (Liability)", "Current Liabilities", "Provisions", "Duties & Taxes",
        "Sundry Creditors", "Fixed Assets", "Investments", "Current Assets", "Deposits (Asset)", "Loans & Advances (Asset)", "Sundry Debtors", "Bank Accounts",
        "Cash-in-Hand", "Suspense A/c"];
    /// <summary>Income and expenses: they start every financial year at nothing.</summary>
    public static readonly string[] Nominal = ["Sales Accounts", "Purchase Accounts", "Direct Expenses", "Direct Incomes", "Indirect Incomes", "Indirect Expenses"];
    public static readonly string[] All = [.. BalanceSheet, .. Nominal];
    /// <summary>Not for own ledgers: customers, vendors, bank accounts and cash boxes are added on their own screens.</summary>
    public static readonly string[] ForOwn = All.Except(["Sundry Creditors", "Sundry Debtors", "Bank Accounts", "Cash-in-Hand", "Suspense A/c"]).ToArray();
}

/// <summary>
/// JV/001/2026-27: an entry no document makes (opening capital, depreciation, provisions, corrections). Debits equal credits.
/// No draft: it counts from saving until it is cancelled, and is never changed.
/// </summary>
public class JournalVoucher : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Number { get; set; } = default!;
    public DateOnly Date { get; set; }
    public string Narration { get; set; } = default!;
    /// <summary>The sum of the debits (= of the credits).</summary>
    public decimal Total { get; set; }
    public string Status { get; set; } = DocStatus.Submitted;
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CancelledAt { get; set; }
    public List<JournalLine> Lines { get; set; } = [];
}

/// <summary>One ledger, on one side. Exactly one of the three ids and <see cref="AccountKey"/> says which.</summary>
public class JournalLine : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid JournalVoucherId { get; set; }
    public int LineNo { get; set; }
    public Guid? CustomerId { get; set; }
    public Guid? VendorId { get; set; }
    public Guid? LedgerAccountId { get; set; }
    /// <summary>A ledger without a row of its own, e.g. "account:Sales" or "expense:RENT".</summary>
    public string? AccountKey { get; set; }
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
}
