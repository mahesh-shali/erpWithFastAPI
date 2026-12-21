using Erp.Api.Services;
using FluentAssertions;

namespace Erp.Api.UnitTests;

/// <summary>Pure rules of the sales flow: production cost, invoice maths, amount in words, GST type, stock status.</summary>
public class SalesRulesTests
{
    [Fact]
    public void Produced_rate_is_consumed_value_plus_other_cost_per_unit()
    {
        Valuation.ProducedRate(1000m, 200m, 4).Should().Be(300m);
        Valuation.ProducedRate(100m, 0m, 3).Should().Be(33.3333m);
        Valuation.ProducedRate(0m, 0m, 5).Should().Be(0m);              // no materials, no cost: comes in at zero
        FluentActions.Invoking(() => Valuation.ProducedRate(10m, 0m, 0)).Should().Throw<ArgumentOutOfRangeException>();
        FluentActions.Invoking(() => Valuation.ProducedRate(-1m, 0m, 1)).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Invoice_line_applies_discount_before_tax()
    {
        // 3 × 99.99 = 299.97, less 10% = 269.97 (299.973 rounded), GST 18% = 48.59
        var l = Money.Line(3, 99.99m, 10m, 18m);
        l.Gross.Should().Be(299.97m);
        l.Amount.Should().Be(269.97m);
        l.Discount.Should().Be(30.00m);
        l.Tax.Should().Be(48.59m);
        Money.Line(1, 100m, 0m, 0m).Should().Be((100m, 0m, 100m, 0m));
    }

    [Fact]
    public void A_line_is_worked_out_from_the_two_decimals_that_are_stored()
    {
        // The rate is saved as 33.33, so 3 of them are 99.99 (not 100).
        Money.Line(3, 33.333m, 0m, 18m).Should().Be((99.99m, 0m, 99.99m, 18m));
    }

    [Theory]
    [InlineData("1234.49", "1234", "-0.49")]
    [InlineData("1234.50", "1235", "0.50")]
    [InlineData("100.00", "100", "0.00")]
    public void Grand_total_is_rounded_to_the_rupee(string exact, string grand, string roundOff)
    {
        var (g, r) = Money.RoundToRupee(decimal.Parse(exact, System.Globalization.CultureInfo.InvariantCulture));
        g.Should().Be(decimal.Parse(grand, System.Globalization.CultureInfo.InvariantCulture));
        r.Should().Be(decimal.Parse(roundOff, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("0", "Rupees Zero Only")]
    [InlineData("7", "Rupees Seven Only")]
    [InlineData("15", "Rupees Fifteen Only")]
    [InlineData("101", "Rupees One Hundred One Only")]
    [InlineData("1180", "Rupees One Thousand One Hundred Eighty Only")]
    [InlineData("120050.5", "Rupees One Lakh Twenty Thousand Fifty and Fifty Paise Only")]
    [InlineData("25000000", "Rupees Two Crore Fifty Lakh Only")]
    [InlineData("1234567890.99", "Rupees One Hundred Twenty Three Crore Forty Five Lakh Sixty Seven Thousand Eight Hundred Ninety and Ninety Nine Paise Only")]
    public void Amount_in_words_uses_indian_numbering(string amount, string words) =>
        AmountInWords.Rupees(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)).Should().Be(words);

    [Theory]
    [InlineData("Maharashtra", "Maharashtra", false)]
    [InlineData("Maharashtra", " maharashtra ", false)]
    [InlineData("Maharashtra", "Karnataka", true)]
    [InlineData("Maharashtra", "MH", false)]   // saved before states were normalized
    [InlineData("27", "Maharashtra", false)]
    [InlineData("MH", "KA", true)]
    [InlineData(null, "Karnataka", false)]     // company state unknown: treat as within the state
    [InlineData("Maharashtra", null, false)]
    public void Different_states_mean_igst(string? company, string? customer, bool inter)
    {
        SalesInvoiceService.IsInterState(company, customer, null).Should().Be(inter);
        SalesInvoiceService.IsInterState(company, customer, "India").Should().Be(inter);
    }

    [Theory]
    [InlineData("Tamil Nadu", "TN", "USA", true)]      // Tennessee, not Tamil Nadu
    [InlineData("Goa", "GA", "United States", true)]   // Georgia, not Goa
    [InlineData("Tamil Nadu", "TN", "india", false)]
    [InlineData("Tamil Nadu", "TN", " IN ", false)]
    [InlineData("Tamil Nadu", null, "USA", false)]     // no state: as before, treated as within the state
    public void A_foreign_party_state_is_never_read_as_an_indian_one(string company, string? state, string country, bool inter) =>
        SalesInvoiceService.IsInterState(company, state, country).Should().Be(inter);

    [Theory]
    [InlineData(-1, 0, "Short")]
    [InlineData(0, 0, "Reorder")]
    [InlineData(4, 5, "Reorder")]
    [InlineData(5, 5, "OK")]
    [InlineData(1, 0, "OK")]
    public void Stock_status_compares_available_with_the_reorder_level(int available, int reorder, string status) =>
        StockDetailsService.StatusOf(available, reorder).Should().Be(status);

    private sealed class At(string utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.Parse(utc, global::System.Globalization.CultureInfo.InvariantCulture);
    }

    [Theory]
    [InlineData("2026-12-15T18:29:00Z", "2026-12-15")]
    [InlineData("2026-12-15T18:30:00Z", "2026-12-16")]   // midnight in India
    [InlineData("2027-03-31T20:00:00Z", "2027-04-01")]   // already the new financial year
    public void Documents_are_dated_by_the_Indian_calendar(string utc, string expected) =>
        new At(utc).BusinessDate().ToString("yyyy-MM-dd").Should().Be(expected);
}
