using System.ComponentModel.DataAnnotations;

namespace Erp.Api.Contracts;

// ---------- Currencies (Master › General) ----------
public record UpsertCurrencyRequest([Required, StringLength(3, MinimumLength = 3)] string Code, [Required, MaxLength(60)] string Name,
    [MaxLength(5)] string? Symbol, bool IsActive = true);
/// <param name="LatestRate">Rupees per unit on <paramref name="LatestRateDate"/> (the newest rate entered), or null.</param>
public record CurrencyDto(Guid Id, string Code, string Name, string? Symbol, bool IsActive, decimal? LatestRate, DateOnly? LatestRateDate);
/// <param name="Rate">Rupees per unit of the currency.</param>
public record CurrencyRateRequest(DateOnly? RateDate, [Range(0.0001, 1_000_000)] decimal Rate);
public record CurrencyRateDto(Guid Id, DateOnly RateDate, decimal Rate);
/// <summary>The rate an invoice dated <paramref name="Date"/> uses: the latest on or before it (null if none).</summary>
public record CurrencyRateOnDto(string Code, DateOnly Date, decimal? Rate, DateOnly? RateDate);
