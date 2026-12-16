using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using Erp.Api.Services;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>Credit notes on issued sales invoices: sales returns (stock back in) and rate differences (ROADMAP.md Phase 2).</summary>
[Collection(ApiCollection.Name)]
public class CreditNoteTests(ApiFactory factory)
{
    private const string Pw = "Passw0rd!";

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

    private sealed record Setup(HttpClient C, Guid Store, ProductDto Item, CustomerDto Buyer, SalesInvoiceDto Invoice);

    /// <summary>An item with 20 in stock, invoiced 5 × ₹500 + 18 % and issued (stock 15).</summary>
    private async Task<Setup> IssuedInvoice()
    {
        var c = await NewOrg();
        var store = (await c.GetFromJsonAsync<List<StoreDto>>("/api/stores"))!.Single(s => s.IsDefault).Id;
        var item = await Ok<ProductDto>(await c.PostAsJsonAsync("/api/products",
            new UpsertProductRequest("CN-" + Guid.NewGuid().ToString("N")[..5], "Valve", null, 500m, 20, TaxRate: 18m)));
        var buyer = await Ok<CustomerDto>(await c.PostAsJsonAsync("/api/customers",
            new UpsertCustomerRequest("Acme " + Guid.NewGuid().ToString("N")[..4], null, "Pune", "India")));
        var inv = await Ok<SalesInvoiceDto>(await c.PostAsJsonAsync("/api/sales-invoices", new UpsertSalesInvoiceRequest(buyer.Id, null, null, null,
            store, null, null, [new SalesInvoiceLineRequest(null, item.Id, 5, 500m)])));
        inv = await Ok<SalesInvoiceDto>(await c.PostAsync($"/api/sales-invoices/{inv.Id}/submit", null));
        return new Setup(c, store, item, buyer, inv);
    }

    private static async Task<int> Stock(HttpClient c, Guid item) => (await c.GetFromJsonAsync<ProductDto>($"/api/products/{item}"))!.StockQuantity;

    [Fact]
    public async Task A_sales_return_brings_the_goods_back_and_blocks_the_invoice_cancel_until_it_is_cancelled()
    {
        var (c, store, item, buyer, inv) = await IssuedInvoice();
        var line = inv.Lines.Single();
        (await Stock(c, item.Id)).Should().Be(15);

        var creditable = (await c.GetFromJsonAsync<List<CreditNoteSourceLineDto>>($"/api/credit-notes/creditable?customerId={buyer.Id}"))!;
        creditable.Should().ContainSingle().Which.Should().BeEquivalentTo(new { InvoiceNumber = inv.Number, Returnable = 5, Creditable = 2500m });

        UpsertCreditNoteRequest Req(int qty, decimal rate, string kind = "Sales Return") =>
            new(buyer.Id, kind, null, null, "Damaged in transit", null, [new CreditNoteLineRequest(line.Id!.Value, qty, rate)]);
        (await Error(await c.PostAsJsonAsync("/api/credit-notes", Req(6, 500m)), HttpStatusCode.BadRequest)).Should().Contain("not yet returned");
        (await Error(await c.PostAsJsonAsync("/api/credit-notes", Req(2, 600m)), HttpStatusCode.BadRequest)).Should().Contain("can't be more");
        (await Error(await c.PostAsJsonAsync("/api/credit-notes", Req(2, 500m, "Refund")), HttpStatusCode.BadRequest)).Should().Contain("Kind");

        // 2 × ₹500 + 18 % = ₹1,180, back into the default store.
        var note = await Ok<CreditNoteDto>(await c.PostAsJsonAsync("/api/credit-notes", Req(2, 500m)));
        note.Should().BeEquivalentTo(new { Kind = "Sales Return", Status = "Draft", StoreId = (Guid?)store, SubTotal = 1000m, TaxTotal = 180m, GrandTotal = 1180m });
        note.Number.Should().MatchRegex(@"^CN/001/\d{4}-\d{2}$");
        note.Lines.Single().Should().BeEquivalentTo(new { InvoiceNumber = inv.Number, Quantity = 2, Rate = 500m, TaxRate = 18m });
        (await Stock(c, item.Id)).Should().Be(15, "a draft moves nothing");

        // A Manager edits and submits but can't cancel; a User only reads.
        var user = await NewUserIn(c, "User");
        (await user.GetFromJsonAsync<CreditNoteDto>($"/api/credit-notes/{note.Id}"))!.Number.Should().Be(note.Number);
        (await user.PostAsJsonAsync("/api/credit-notes", Req(1, 500m))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        await Ok<CreditNoteDto>(await c.PostAsync($"/api/credit-notes/{note.Id}/submit", null));
        (await Stock(c, item.Id)).Should().Be(17);
        (await c.GetFromJsonAsync<List<CreditNoteSourceLineDto>>($"/api/credit-notes/creditable?customerId={buyer.Id}"))!
            .Single().Should().BeEquivalentTo(new { Returnable = 3, Creditable = 1500m });
        (await Error(await c.PostAsJsonAsync("/api/credit-notes", Req(4, 500m)), HttpStatusCode.BadRequest)).Should().Contain("Only 3");

        (await Error(await c.PostAsync($"/api/sales-invoices/{inv.Id}/cancel", null), HttpStatusCode.BadRequest)).Should().Contain(note.Number);
        var manager = await NewUserIn(c, "Manager");
        (await manager.PostAsync($"/api/credit-notes/{note.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var cancelled = await Ok<CreditNoteDto>(await c.PostAsync($"/api/credit-notes/{note.Id}/cancel", null));
        cancelled.Status.Should().Be("Cancelled");
        (await Stock(c, item.Id)).Should().Be(15);
        (await c.GetFromJsonAsync<List<CreditNoteSourceLineDto>>($"/api/credit-notes/creditable?customerId={buyer.Id}"))!
            .Single().Should().BeEquivalentTo(new { Returnable = 5, Creditable = 2500m });

        await Ok<SalesInvoiceDto>(await c.PostAsync($"/api/sales-invoices/{inv.Id}/cancel", null));
        (await Stock(c, item.Id)).Should().Be(20);
        (await c.GetFromJsonAsync<List<CreditNoteSourceLineDto>>($"/api/credit-notes/creditable?customerId={buyer.Id}"))!.Should().BeEmpty();
    }

    [Fact]
    public async Task A_rate_difference_credits_part_of_the_amount_without_moving_stock()
    {
        var (c, store, item, buyer, inv) = await IssuedInvoice();
        var line = inv.Lines.Single();
        UpsertCreditNoteRequest Req(int qty, decimal rate) =>
            new(buyer.Id, "Rate Difference", null, null, "Price revised to ₹480", null, [new CreditNoteLineRequest(line.Id!.Value, qty, rate)]);

        // 5 × ₹20 = ₹100 + 18 % = ₹118; no store, no stock.
        var note = await Ok<CreditNoteDto>(await c.PostAsJsonAsync("/api/credit-notes", Req(5, 20m)));
        note.Should().BeEquivalentTo(new { StoreId = (Guid?)null, SubTotal = 100m, TaxTotal = 18m, GrandTotal = 118m });
        (await Error(await c.PostAsync($"/api/sales-invoices/{inv.Id}/cancel", null), HttpStatusCode.BadRequest))
            .Should().Contain("Credit note", "a draft note blocks the cancel too");
        await Ok<CreditNoteDto>(await c.PostAsync($"/api/credit-notes/{note.Id}/submit", null));
        (await Stock(c, item.Id)).Should().Be(15);
        (await Error(await c.PostAsJsonAsync("/api/credit-notes", Req(5, 490m)), HttpStatusCode.BadRequest)).Should().Contain("left to credit");
        (await Error(await c.PostAsJsonAsync("/api/credit-notes", Req(6, 10m)), HttpStatusCode.BadRequest)).Should().Contain("only 5");

        var list = (await c.GetFromJsonAsync<PagedResult<CreditNoteSummaryDto>>($"/api/credit-notes?salesInvoiceId={inv.Id}"))!;
        list.Items.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Kind = "Rate Difference", Status = "Submitted", GrandTotal = 118m });
        (await c.GetFromJsonAsync<PagedResult<CreditNoteSummaryDto>>("/api/credit-notes?kind=Sales%20Return"))!.Items.Should().BeEmpty();

        // Another customer's invoice, a draft invoice and a future date are refused.
        var other = await Ok<CustomerDto>(await c.PostAsJsonAsync("/api/customers", new UpsertCustomerRequest("Other " + Guid.NewGuid().ToString("N")[..4], null, null, null)));
        (await Error(await c.PostAsJsonAsync("/api/credit-notes", Req(1, 10m) with { CustomerId = other.Id }), HttpStatusCode.BadRequest))
            .Should().Contain("another customer");
        var draft = await Ok<SalesInvoiceDto>(await c.PostAsJsonAsync("/api/sales-invoices", new UpsertSalesInvoiceRequest(buyer.Id, null, null, null,
            store, null, null, [new SalesInvoiceLineRequest(null, item.Id, 1, 500m)])));
        (await Error(await c.PostAsJsonAsync("/api/credit-notes", new UpsertCreditNoteRequest(buyer.Id, "Rate Difference", null, null, "x y z", null,
            [new CreditNoteLineRequest(draft.Lines.Single().Id!.Value, 1, 10m)])), HttpStatusCode.BadRequest)).Should().Contain("only issued");
        (await Error(await c.PostAsJsonAsync("/api/credit-notes", Req(1, 10m) with { NoteDate = TimeProvider.System.BusinessDate().AddDays(2) }),
            HttpStatusCode.BadRequest)).Should().Contain("future");

        // Other organizations see nothing.
        (await (await NewOrg()).GetAsync($"/api/credit-notes/{note.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
