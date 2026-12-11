namespace Erp.Api.Domain;

/// <summary>
/// Master › General › Currencies: foreign currencies used on export invoices (INR is the books' currency and is not listed),
/// with their daily rates (<see cref="CurrencyRate"/>: rupees per unit).
/// </summary>
public class Currency : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    /// <summary>ISO 4217 code, e.g. USD.</summary>
    public string Code { get; set; } = default!;
    public string Name { get; set; } = default!;
    public string? Symbol { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<CurrencyRate> Rates { get; set; } = [];
}

/// <summary>"Currency today": rupees per unit of the currency on a date; an invoice uses the latest rate on or before its date.</summary>
public class CurrencyRate : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid CurrencyId { get; set; }
    public DateOnly RateDate { get; set; }
    public decimal Rate { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Kinds of sales invoice: a domestic tax invoice, or an export invoice in a foreign currency.</summary>
public static class InvoiceType
{
    public const string Domestic = "Domestic";
    public const string Export = "Export";
    public static readonly string[] All = [Domestic, Export];
}

/// <summary>GST on an export: zero-rated under a Letter of Undertaking (no IGST), or with IGST paid (refund claimed later).</summary>
public static class ExportTaxMode
{
    public const string Lut = "LUT";
    public const string Igst = "IGST";
    public static readonly string[] All = [Lut, Igst];
}
