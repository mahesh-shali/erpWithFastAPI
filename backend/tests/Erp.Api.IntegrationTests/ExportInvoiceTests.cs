using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using Erp.Api.Services;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>Currency master with daily rates, and export invoices (ROADMAP.md Phase 2).</summary>
[Collection(ApiCollection.Name)]
public class ExportInvoiceTests(ApiFactory factory)
{
    private const string Pw = "Passw0rd!";
    private static DateOnly Today => TimeProvider.System.BusinessDate();

    private async Task<HttpClient> NewOrg()
    {
        var c = factory.CreateClient();
        var res = await c.PostAsJsonAsync("/api/auth/register",
            new RegisterRequest("Org " + Guid.NewGuid().ToString("N")[..6], $"owner{Guid.NewGuid():N}@x.com", Pw, "Owner"));
        res.EnsureSuccessStatusCode();
        var auth = (await res.Content.ReadFromJsonAsync<AuthResponse>())!;
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return c;
    }

    private async Task<HttpClient> NewUserIn(HttpClient owner, string role)
    {
        var email = $"{role.ToLowerInvariant()}{Guid.NewGuid():N}@x.com";
        (await owner.PostAsJsonAsync("/api/users", new CreateUserRequest(email, role, Pw, role))).EnsureSuccessStatusCode();
        var c = factory.CreateClient();
        var auth = (await (await c.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, Pw))).Content.ReadFromJsonAsync<AuthResponse>())!;
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return c;
    }

    private static async Task<T> Ok<T>(HttpResponseMessage res)
    {
        if (!res.IsSuccessStatusCode) throw new Exception($"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return (await res.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task<string> Error(HttpResponseMessage res, HttpStatusCode expected)
    {
        res.StatusCode.Should().Be(expected, await res.Content.ReadAsStringAsync());
        return await res.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task Currencies_keep_daily_rates_and_an_invoice_uses_the_latest_on_its_date()
    {
        var c = await NewOrg();
        var usd = await Ok<CurrencyDto>(await c.PostAsJsonAsync("/api/currencies", new UpsertCurrencyRequest("usd", "US Dollar", "$")));
        usd.Should().BeEquivalentTo(new { Code = "USD", IsActive = true, LatestRate = (decimal?)null });
        (await Error(await c.PostAsJsonAsync("/api/currencies", new UpsertCurrencyRequest("USD", "Again", null)), HttpStatusCode.Conflict))
            .Should().Contain("already exists");
        (await Error(await c.PostAsJsonAsync("/api/currencies", new UpsertCurrencyRequest("INR", "Rupee", "₹")), HttpStatusCode.BadRequest))
            .Should().Contain("INR");

        await Ok<CurrencyRateDto>(await c.PostAsJsonAsync($"/api/currencies/{usd.Id}/rates", new CurrencyRateRequest(Today.AddDays(-3), 83.10m)));
        await Ok<CurrencyRateDto>(await c.PostAsJsonAsync($"/api/currencies/{usd.Id}/rates", new CurrencyRateRequest(null, 83.25m)));
        var replaced = await Ok<CurrencyRateDto>(await c.PostAsJsonAsync($"/api/currencies/{usd.Id}/rates", new CurrencyRateRequest(Today, 83.3m)));
        replaced.Rate.Should().Be(83.3m);
        (await Error(await c.PostAsJsonAsync($"/api/currencies/{usd.Id}/rates", new CurrencyRateRequest(Today.AddDays(1), 84m)),
            HttpStatusCode.BadRequest)).Should().Contain("future");
        (await c.GetFromJsonAsync<List<CurrencyRateDto>>($"/api/currencies/{usd.Id}/rates"))!.Select(r => r.Rate).Should().Equal(83.3m, 83.10m);
        (await c.GetFromJsonAsync<List<CurrencyDto>>("/api/currencies"))!.Single().LatestRate.Should().Be(83.3m);

        var yesterday = (await c.GetFromJsonAsync<CurrencyRateOnDto>($"/api/currencies/rate?code=USD&date={Today.AddDays(-1):yyyy-MM-dd}"))!;
        yesterday.Should().BeEquivalentTo(new { Rate = 83.10m, RateDate = Today.AddDays(-3) });
        (await c.GetFromJsonAsync<CurrencyRateOnDto>($"/api/currencies/rate?code=USD&date={Today.AddDays(-10):yyyy-MM-dd}"))!.Rate.Should().BeNull();

        // Users read currencies (export invoices pick them) but don't maintain them; other organizations don't see them.
        var user = await NewUserIn(c, "User");
        (await user.GetFromJsonAsync<List<CurrencyDto>>("/api/currencies"))!.Should().ContainSingle();
        (await user.PostAsJsonAsync("/api/currencies", new UpsertCurrencyRequest("EUR", "Euro", "€"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await (await NewOrg()).GetFromJsonAsync<List<CurrencyDto>>("/api/currencies"))!.Should().BeEmpty();
    }

    [Fact]
    public async Task An_export_invoice_converts_foreign_rates_and_is_zero_rated_under_lut_or_pays_igst()
    {
        var c = await NewOrg();
        var store = (await c.GetFromJsonAsync<List<StoreDto>>("/api/stores"))!.Single(s => s.IsDefault).Id;
        var item = await Ok<ProductDto>(await c.PostAsJsonAsync("/api/products",
            new UpsertProductRequest("EX-" + Guid.NewGuid().ToString("N")[..5], "Valve", null, 500m, 20, TaxRate: 18m)));
        var buyer = await Ok<CustomerDto>(await c.PostAsJsonAsync("/api/customers",
            new UpsertCustomerRequest("Gulf Trading " + Guid.NewGuid().ToString("N")[..4], null, "Dubai", "United Arab Emirates")));
        UpsertSalesInvoiceRequest Req(ExportDetailsRequest? export, decimal? foreignRate = 10m) => new(buyer.Id, null, null, null, store, null, null,
            [new SalesInvoiceLineRequest(null, item.Id, 5, 0m, ForeignRate: foreignRate)], Export: export);
        var lut = new ExportDetailsRequest("USD", null, "LUT", "Nhava Sheva", "Jebel Ali", "United Arab Emirates", "SB-1234", Today);

        (await Error(await c.PostAsJsonAsync("/api/sales-invoices", Req(lut)), HttpStatusCode.BadRequest)).Should().Contain("Add USD");
        var usd = await Ok<CurrencyDto>(await c.PostAsJsonAsync("/api/currencies", new UpsertCurrencyRequest("USD", "US Dollar", "$")));
        (await Error(await c.PostAsJsonAsync("/api/sales-invoices", Req(lut)), HttpStatusCode.BadRequest)).Should().Contain("No USD rate");
        await Ok<CurrencyRateDto>(await c.PostAsJsonAsync($"/api/currencies/{usd.Id}/rates", new CurrencyRateRequest(null, 80m)));
        (await Error(await c.PostAsJsonAsync("/api/sales-invoices", Req(lut, null)), HttpStatusCode.BadRequest)).Should().Contain("rate in USD");
        (await Error(await c.PostAsJsonAsync("/api/sales-invoices", Req(lut with { TaxMode = "None" })), HttpStatusCode.BadRequest))
            .Should().Contain("LUT");

        // LUT: 5 × $10 at ₹80 = ₹4,000, no GST.
        var inv = await Ok<SalesInvoiceDto>(await c.PostAsJsonAsync("/api/sales-invoices", Req(lut)));
        inv.Should().BeEquivalentTo(new { InvoiceType = "Export", SubTotal = 4000m, TaxTotal = 0m, GrandTotal = 4000m, InterState = true });
        inv.Lines.Single().Should().BeEquivalentTo(new { Rate = 800m, ForeignRate = 10m, TaxRate = 0m });
        inv.Export.Should().BeEquivalentTo(new
        {
            CurrencyCode = "USD", ExchangeRate = 80m, TaxMode = "LUT", PortOfLoading = "Nhava Sheva", ShippingBillNo = "SB-1234",
            ForeignTaxable = 50m, ForeignTotal = 50m,
        });

        // IGST paid, with the rate typed on the invoice: 5 × $10 at ₹82.50 = ₹4,125 + 18% = ₹4,867.50 → ₹4,868.
        var igst = await Ok<SalesInvoiceDto>(await c.PutAsJsonAsync($"/api/sales-invoices/{inv.Id}", Req(lut with { TaxMode = "IGST", ExchangeRate = 82.5m })));
        igst.Should().BeEquivalentTo(new { SubTotal = 4125m, TaxTotal = 742.5m, GrandTotal = 4868m, RoundOff = 0.5m });
        igst.Export!.ForeignTotal.Should().Be(59.01m);

        // Issuing moves the stock like any invoice.
        await Ok<SalesInvoiceDto>(await c.PostAsync($"/api/sales-invoices/{inv.Id}/submit", null));
        (await c.GetFromJsonAsync<ProductDto>($"/api/products/{item.Id}"))!.StockQuantity.Should().Be(15);
        var exports = (await c.GetFromJsonAsync<PagedResult<SalesInvoiceSummaryDto>>("/api/sales-invoices?type=Export"))!;
        exports.Items.Should().ContainSingle().Which.Should().BeEquivalentTo(new { InvoiceType = "Export", CurrencyCode = "USD" });
        (await c.GetFromJsonAsync<PagedResult<SalesInvoiceSummaryDto>>("/api/sales-invoices?type=Domestic"))!.Items.Should().BeEmpty();

        // A currency on invoices can't be deleted or renamed.
        (await Error(await c.DeleteAsync($"/api/currencies/{usd.Id}"), HttpStatusCode.Conflict)).Should().Contain("inactive");
        (await Error(await c.PutAsJsonAsync($"/api/currencies/{usd.Id}", new UpsertCurrencyRequest("USX", "US Dollar", "$")),
            HttpStatusCode.BadRequest)).Should().Contain("can't change");

        // A domestic invoice is unchanged: the rupee rate as given, the item's GST.
        var domestic = await Ok<SalesInvoiceDto>(await c.PostAsJsonAsync("/api/sales-invoices", new UpsertSalesInvoiceRequest(buyer.Id, null, null, null,
            store, null, null, [new SalesInvoiceLineRequest(null, item.Id, 1, 500m)])));
        domestic.Should().BeEquivalentTo(new { InvoiceType = "Domestic", Export = (ExportDetailsDto?)null, GrandTotal = 590m });
    }
}
