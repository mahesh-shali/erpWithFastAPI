using System.ComponentModel.DataAnnotations;

namespace Erp.Api.Contracts;

// Accounts › Journal Vouchers.

/// <param name="OwnId">Set on the ledgers the organization made itself: only those can be changed.</param>
public record JournalLedgerDto(string Key, string Name, string Group, Guid? OwnId);
/// <param name="Groups">What an own ledger can belong to.</param>
public record JournalLedgersDto(IReadOnlyList<JournalLedgerDto> Ledgers, IReadOnlyList<string> Groups);
public record UpsertLedgerAccountRequest([Required, StringLength(100, MinimumLength = 2)] string Name, [Required] string Group);

/// <param name="Ledger">A ledger's key. One of the two amounts is 0.</param>
public record JournalLineRequest(
    [Required] string Ledger,
    [Range(0, 99999999999.99)] decimal Debit,
    [Range(0, 99999999999.99)] decimal Credit);
public record CreateJournalVoucherRequest(
    DateOnly? Date,
    [Required, StringLength(500, MinimumLength = 3)] string Narration,
    [Required, MinLength(2), MaxLength(50)] IReadOnlyList<JournalLineRequest> Lines);

public record JournalVoucherSummaryDto(Guid Id, string Number, DateOnly Date, string Narration, decimal Total, string Status);
public record JournalLineDto(int LineNo, string Ledger, string Name, string Group, decimal Debit, decimal Credit);
public record JournalVoucherDto(Guid Id, string Number, DateOnly Date, string Narration, decimal Total, string Status, string AmountInWords, string? CreatedBy,
    DateTime CreatedAt, DateTime? CancelledAt, IReadOnlyList<JournalLineDto> Lines);
