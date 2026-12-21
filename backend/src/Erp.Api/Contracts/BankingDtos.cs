using System.ComponentModel.DataAnnotations;

namespace Erp.Api.Contracts;

// ---- Bank accounts. CanRecord = the plan includes bank transactions (without it everything stays readable and cancellable).
public record BankAccountDto(Guid Id, string Name, string AccountType, string? BankName, string? AccountNo, string? Ifsc,
    decimal OpeningBalance, DateOnly OpeningDate, bool IsActive, decimal Balance, decimal ClearedBalance);
public record BankAccountsDto(bool CanRecord, IReadOnlyList<BankAccountDto> Accounts);
/// <summary>For the pickers: no balance and no account number.</summary>
public record BankAccountLookupDto(Guid Id, string Name, string AccountType, DateOnly OpeningDate, bool IsActive);
public record BankAccountLookupsDto(bool CanRecord, IReadOnlyList<BankAccountLookupDto> Accounts);

public record UpsertBankAccountRequest(
    [Required, StringLength(100, MinimumLength = 2)] string Name,
    [Required] string AccountType,
    [StringLength(100)] string? BankName,
    [RegularExpression("^[0-9A-Za-z]{6,34}$", ErrorMessage = "Account number must be 6 to 34 letters or digits.")] string? AccountNo,
    [RegularExpression("^[A-Za-z]{4}0[A-Za-z0-9]{6}$", ErrorMessage = "IFSC must look like HDFC0001234.")] string? Ifsc,
    [Range(-99999999999.99, 99999999999.99)] decimal OpeningBalance,
    DateOnly OpeningDate,
    bool IsActive = true);

// ---- Receipts and payments
public record AllocationRequest(
    [Required] string Kind, Guid DocumentId,
    [Range(0, 99999999999.99)] decimal Amount,
    [Range(0, 99999999999.99)] decimal Deduction);

/// <summary>From a customer / to a vendor (<see cref="PartyId"/>, with allocations), or other income / a direct expense (<see cref="Head"/>).</summary>
public record RecordMoneyRequest(
    Guid AccountId, DateOnly? Date, Guid? PartyId,
    [StringLength(100)] string? Head,
    [StringLength(200)] string? PartyName,
    [Required] string Mode,
    [StringLength(50)] string? Reference,
    [Range(0.01, 99999999999.99)] decimal Amount,
    [StringLength(500)] string? Remarks,
    [MaxLength(200)] IReadOnlyList<AllocationRequest>? Allocations);

public record AllocateRequest([Required, MaxLength(200)] IReadOnlyList<AllocationRequest> Allocations);

public record AllocationDto(string Kind, Guid DocumentId, string Number, DateOnly Date, decimal Total, decimal Amount, decimal Deduction);

public record MoneySummaryDto(Guid Id, string Number, string Kind, DateOnly Date, string Account, string? Party, string? Head, string Mode,
    string? Reference, decimal Amount, decimal Unallocated, string Status);

public record MoneyDto(Guid Id, string Number, string Kind, DateOnly Date, Guid AccountId, string Account, Guid? PartyId, string? Party, string? Head,
    string Mode, string? Reference, decimal Amount, decimal Unallocated, string? Remarks, string Status, DateOnly? ClearedOn, string AmountInWords,
    string? CreatedBy, DateTime CreatedAt, DateTime? CancelledAt, IReadOnlyList<AllocationDto> Allocations);

/// <summary>An issued document with money still to come or to pay: Total − Noted (credit / debit notes) − Settled = Outstanding.</summary>
public record OpenItemDto(string Kind, Guid DocumentId, string Number, string? Reference, DateOnly Date, DateOnly? DueDate, Guid PartyId, string Party,
    decimal Total, decimal Noted, decimal Settled, decimal Outstanding);

public record SettlementEntryDto(Guid Id, string Number, DateOnly Date, decimal Amount, decimal Deduction);
public record SettlementDto(decimal Total, decimal Noted, decimal Settled, decimal Outstanding, IReadOnlyList<SettlementEntryDto> Entries);

// ---- Bank transactions (statement)
public record TransferRequest(
    Guid FromAccountId, Guid ToAccountId, DateOnly? Date,
    [Required] string Mode,
    [Range(0.01, 99999999999.99)] decimal Amount,
    [StringLength(50)] string? Reference,
    [StringLength(500)] string? Remarks);

/// <param name="ClearedOn">The date on the bank's statement; null takes the tick off again.</param>
public record ClearRequest(Guid AccountId, DateOnly? ClearedOn);

public record StatementRowDto(Guid Id, string Number, string Kind, DateOnly Date, string Details, string Mode, string? Reference,
    decimal MoneyIn, decimal MoneyOut, decimal Balance, DateOnly? ClearedOn);

/// <param name="Opening">Balance before <paramref name="From"/>; Closing the one at the end of <paramref name="To"/>.</param>
/// <param name="BankBalance">What the bank's own statement should show today: opening balance + ticked-off transactions.</param>
public record BankStatementDto(Guid AccountId, string Account, DateOnly From, DateOnly To, decimal Opening, decimal MoneyIn, decimal MoneyOut,
    decimal Closing, decimal BookBalance, decimal BankBalance, int NotCleared, IReadOnlyList<StatementRowDto> Rows);

// ---- Expense bills
public record ExpenseBillLineRequest(
    [Required, StringLength(200, MinimumLength = 2)] string Description,
    [RegularExpression(@"\d{4,8}", ErrorMessage = "A SAC / HSN code has 4 to 8 digits.")] string? SacCode,
    [Range(0.01, 99999999999.99)] decimal Amount,
    [Range(0, 100)] decimal TaxRate);

public record CreateExpenseBillRequest(
    Guid VendorId,
    [Required, StringLength(100, MinimumLength = 2)] string Head,
    DateOnly? BillDate,
    [Required, StringLength(50)] string VendorBillNo,
    DateOnly VendorBillDate, DateOnly? DueDate,
    [StringLength(500)] string? Remarks,
    [Required, MinLength(1), MaxLength(50)] IReadOnlyList<ExpenseBillLineRequest> Lines);

public record ExpenseBillLineDto(int LineNo, string Description, string? SacCode, decimal Amount, decimal TaxRate, decimal TaxAmount);
public record ExpenseBillSummaryDto(Guid Id, string Number, DateOnly BillDate, string VendorName, string Head, string VendorBillNo, DateOnly DueDate,
    decimal GrandTotal, decimal Outstanding, string Status);
public record ExpenseBillDto(Guid Id, string Number, Guid VendorId, string VendorName, string? VendorTaxId, string Head, DateOnly BillDate,
    string VendorBillNo, DateOnly VendorBillDate, DateOnly DueDate, string? Remarks, string Status, decimal SubTotal, decimal TaxTotal,
    decimal RoundOff, decimal GrandTotal, bool IsInterState, string AmountInWords, string? CreatedBy, DateTime CreatedAt, DateTime? CancelledAt,
    IReadOnlyList<ExpenseBillLineDto> Lines);
