namespace Erp.Api.Contracts;

// Accounts › Profit & Loss and Balance Sheet.

/// <param name="Key">The ledger it is (its statement explains the figure), "profit-this-year", or null for a figure that has no ledger, such as the stock.</param>
public record StatementLineDto(string? Key, string Name, decimal Amount);
public record StatementGroupDto(string Name, decimal Amount, IReadOnlyList<StatementLineDto> Lines);

/// <param name="Income">Sales and direct incomes; income positive.</param>
/// <param name="Costs">What those sales cost: opening stock, purchases, direct expenses, less the closing stock (negative).</param>
/// <param name="Notes">What the reader should know about the figures.</param>
public record ProfitAndLossDto(DateOnly From, DateOnly To, IReadOnlyList<StatementGroupDto> Income, IReadOnlyList<StatementGroupDto> Costs, decimal GrossProfit,
    IReadOnlyList<StatementGroupDto> OtherIncome, IReadOnlyList<StatementGroupDto> Expenses, decimal NetProfit, IReadOnlyList<string> Notes);

public record BalanceSheetDto(DateOnly Date, IReadOnlyList<StatementGroupDto> Liabilities, IReadOnlyList<StatementGroupDto> Assets, decimal TotalLiabilities,
    decimal TotalAssets, IReadOnlyList<string> Notes);
