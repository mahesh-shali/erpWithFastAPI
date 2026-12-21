namespace Erp.Api.Contracts;

// Accounts › General Ledger. Balances: debit positive, credit negative.

/// <param name="Key">Names the ledger in the statement request.</param>
/// <param name="Group">As in Tally: Sundry Debtors, Duties & Taxes, …</param>
public record TrialBalanceRowDto(string Key, string Name, string Group, decimal Opening, decimal Debit, decimal Credit, decimal Closing);
public record TrialBalanceDto(DateOnly From, DateOnly To, IReadOnlyList<TrialBalanceRowDto> Rows, decimal OpeningDebit, decimal OpeningCredit,
    decimal Debit, decimal Credit, decimal ClosingDebit, decimal ClosingCredit);

/// <param name="Against">The other side of the entry.</param>
/// <param name="Route">The screen that shows the document.</param>
public record LedgerRowDto(Guid Id, DateOnly Date, string Type, string Number, string Route, string Against, string? Reference, decimal Debit, decimal Credit, decimal Balance);
public record LedgerStatementDto(string Key, string Name, string Group, DateOnly From, DateOnly To, decimal Opening, decimal Debit, decimal Credit, decimal Closing,
    IReadOnlyList<LedgerRowDto> Rows);
