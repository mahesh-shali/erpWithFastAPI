using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface ICurrencyService
{
    Task<IReadOnlyList<CurrencyDto>> ListAsync(bool activeOnly, CancellationToken ct);
    Task<CurrencyDto> CreateAsync(UpsertCurrencyRequest req, CancellationToken ct);
    Task<CurrencyDto> UpdateAsync(Guid id, UpsertCurrencyRequest req, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<CurrencyRateDto>> RatesAsync(Guid id, CancellationToken ct);
    /// <summary>Sets the rate for a date (replacing one already entered for that date).</summary>
    Task<CurrencyRateDto> SetRateAsync(Guid id, CurrencyRateRequest req, CancellationToken ct);
    Task DeleteRateAsync(Guid id, Guid rateId, CancellationToken ct);
    Task<CurrencyRateOnDto> RateOnAsync(string code, DateOnly? date, CancellationToken ct);
}

/// <summary>Currencies and their daily rates (Master › General › Currencies), used by export invoices.</summary>
public sealed class CurrencyService(ErpDbContext db, TimeProvider clock) : ICurrencyService
{
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<IReadOnlyList<CurrencyDto>> ListAsync(bool activeOnly, CancellationToken ct) =>
        await db.Currencies.AsNoTracking().Where(c => !activeOnly || c.IsActive).OrderBy(c => c.Code)
            .Select(c => new CurrencyDto(c.Id, c.Code, c.Name, c.Symbol, c.IsActive,
                c.Rates.OrderByDescending(r => r.RateDate).Select(r => (decimal?)r.Rate).FirstOrDefault(),
                c.Rates.OrderByDescending(r => r.RateDate).Select(r => (DateOnly?)r.RateDate).FirstOrDefault()))
            .ToListAsync(ct);

    private async Task<CurrencyDto> GetAsync(Guid id, CancellationToken ct) =>
        (await ListAsync(false, ct)).FirstOrDefault(c => c.Id == id) ?? throw new NotFoundException("Currency not found.");

    public async Task<CurrencyDto> CreateAsync(UpsertCurrencyRequest req, CancellationToken ct)
    {
        var code = Code(req.Code);
        if (await db.Currencies.AnyAsync(c => c.Code == code, ct)) throw new ConflictException($"Currency {code} already exists.");
        var c = new Currency { Id = Guid.NewGuid(), Code = code, Name = req.Name.Trim(), Symbol = Clean(req.Symbol), IsActive = req.IsActive };
        db.Currencies.Add(c);
        await db.SaveChangesAsync(ct);
        return await GetAsync(c.Id, ct);
    }

    public async Task<CurrencyDto> UpdateAsync(Guid id, UpsertCurrencyRequest req, CancellationToken ct)
    {
        var c = await db.Currencies.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Currency not found.");
        var code = Code(req.Code);
        if (code != c.Code)
        {
            if (await db.SalesInvoices.AnyAsync(i => i.CurrencyCode == c.Code, ct))
                throw new DomainException($"{c.Code} is used on invoices; its code can't change.");
            if (await db.Currencies.AnyAsync(x => x.Code == code && x.Id != id, ct)) throw new ConflictException($"Currency {code} already exists.");
        }
        c.Code = code;
        c.Name = req.Name.Trim();
        c.Symbol = Clean(req.Symbol);
        c.IsActive = req.IsActive;
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var c = await db.Currencies.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Currency not found.");
        if (await db.SalesInvoices.AnyAsync(i => i.CurrencyCode == c.Code, ct))
            throw new ConflictException($"{c.Code} is used on invoices and can't be deleted; make it inactive instead.");
        db.Currencies.Remove(c);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<CurrencyRateDto>> RatesAsync(Guid id, CancellationToken ct)
    {
        if (!await db.Currencies.AnyAsync(c => c.Id == id, ct)) throw new NotFoundException("Currency not found.");
        return await db.CurrencyRates.AsNoTracking().Where(r => r.CurrencyId == id).OrderByDescending(r => r.RateDate).Take(400)
            .Select(r => new CurrencyRateDto(r.Id, r.RateDate, r.Rate)).ToListAsync(ct);
    }

    public async Task<CurrencyRateDto> SetRateAsync(Guid id, CurrencyRateRequest req, CancellationToken ct)
    {
        if (!await db.Currencies.AnyAsync(c => c.Id == id, ct)) throw new NotFoundException("Currency not found.");
        var date = req.RateDate ?? Today;
        if (date > Today) throw new DomainException("A rate can't be entered for a future date.");
        if (req.Rate <= 0) throw new DomainException("The rate must be more than zero.");
        var rate = await db.CurrencyRates.FirstOrDefaultAsync(r => r.CurrencyId == id && r.RateDate == date, ct);
        if (rate is null)
        {
            rate = new CurrencyRate { Id = Guid.NewGuid(), CurrencyId = id, RateDate = date };
            db.CurrencyRates.Add(rate);
        }
        rate.Rate = Math.Round(req.Rate, 4, MidpointRounding.AwayFromZero);
        await db.SaveChangesAsync(ct);
        return new CurrencyRateDto(rate.Id, rate.RateDate, rate.Rate);
    }

    public async Task DeleteRateAsync(Guid id, Guid rateId, CancellationToken ct)
    {
        var deleted = await db.CurrencyRates.Where(r => r.Id == rateId && r.CurrencyId == id).ExecuteDeleteAsync(ct);
        if (deleted == 0) throw new NotFoundException("Rate not found.");
    }

    public async Task<CurrencyRateOnDto> RateOnAsync(string code, DateOnly? date, CancellationToken ct)
    {
        var on = date ?? Today;
        var c = Code(code);
        var rate = await db.CurrencyRates.AsNoTracking()
            .Where(r => r.RateDate <= on && db.Currencies.Any(x => x.Id == r.CurrencyId && x.Code == c))
            .OrderByDescending(r => r.RateDate).Select(r => new { r.Rate, r.RateDate }).FirstOrDefaultAsync(ct);
        return new CurrencyRateOnDto(c, on, rate?.Rate, rate?.RateDate);
    }

    private static string Code(string code)
    {
        var c = code.Trim().ToUpperInvariant();
        if (c.Length != 3 || !c.All(char.IsAsciiLetterUpper)) throw new DomainException("The code is three letters, e.g. USD.");
        if (c == "INR") throw new DomainException("INR is the books' currency and needs no entry.");
        return c;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
