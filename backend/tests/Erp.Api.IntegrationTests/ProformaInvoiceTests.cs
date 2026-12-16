using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using Erp.Api.Services;
using Erp.Api.Domain;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>Proforma Invoice (ROADMAP.md Phase 2): from a confirmed Customer P.O., Draft → Issued → Cancelled, no stock.</summary>
[Collection(ApiCollection.Name)]
public class ProformaInvoiceTests(ApiFactory factory)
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
    public async Task A_proforma_is_issued_for_a_confirmed_po_with_an_advance_then_cancelled()
    {
        var c = await NewOrg();
        var item = await Ok<ProductDto>(await c.PostAsJsonAsync("/api/products",
            new UpsertProductRequest("PI-" + Guid.NewGuid().ToString("N")[..5], "Valve", null, 500m, 0, TaxRate: 18m)));
        var cust = await Ok<CustomerDto>(await c.PostAsJsonAsync("/api/customers",
            new UpsertCustomerRequest("Delta " + Guid.NewGuid().ToString("N")[..4], null, "Pune", "India", State: "Maharashtra", TaxId: "27ABCDE1234F1Z5")));
        var po = await Ok<CustomerPoDto>(await c.PostAsJsonAsync("/api/customer-pos", new UpsertCustomerPoRequest(cust.Id,
            "PO-" + Guid.NewGuid().ToString("N")[..6], null, null, null, [new CustomerPoLineRequest(item.Id, 10, 500m)])));
        UpsertProformaInvoiceRequest Req(int qty, decimal advance = 30m) =>
            new(po.Id, null, Today.AddDays(15), advance, "30% advance, balance before dispatch", null, [new ProformaLineRequest(po.Lines[0].Id, qty)]);

        // Only for a confirmed (authorized) P.O.
        (await Error(await c.PostAsJsonAsync("/api/proforma-invoices", Req(2)), HttpStatusCode.BadRequest)).Should().Contain("confirmed P.O.");
        await Ok<ApprovalResultDto>(await c.PostAsync($"/api/approvals/customer-po/{po.Id}/approve", null));

        (await Error(await c.PostAsJsonAsync("/api/proforma-invoices", Req(11)), HttpStatusCode.BadRequest)).Should().Contain("left to invoice");
        (await Error(await c.PostAsJsonAsync("/api/proforma-invoices", Req(2, 120m)), HttpStatusCode.BadRequest)).Should().NotBeEmpty();
        var pi = await Ok<ProformaInvoiceDto>(await c.PostAsJsonAsync("/api/proforma-invoices", Req(2)));
        pi.Number.Should().Be($"PI/001/{FinancialYear.Label(Today)}");
        pi.Should().BeEquivalentTo(new
        {
            Status = "Draft", SubTotal = 1000m, TaxTotal = 180m, GrandTotal = 1180m, AdvancePercent = 30m, AdvanceAmount = 354m,
            BillingName = cust.Name, BillingTaxId = "27ABCDE1234F1Z5", CustomerPoNumber = po.Number,
            AmountInWords = "Rupees One Thousand One Hundred Eighty Only",
        });
        pi.Lines.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Quantity = 2, Rate = 500m, TaxRate = 18m, Total = 1180m, ToInvoice = 10 });

        // Edit the draft: the whole P.O.
        pi = await Ok<ProformaInvoiceDto>(await c.PutAsJsonAsync($"/api/proforma-invoices/{pi.Id}", Req(10, 50m)));
        pi.Should().BeEquivalentTo(new { GrandTotal = 5900m, AdvanceAmount = 2950m });

        // Issue: final; it moves no stock and the P.O. still has everything to invoice.
        pi = await Ok<ProformaInvoiceDto>(await c.PostAsync($"/api/proforma-invoices/{pi.Id}/submit", null));
        pi.Status.Should().Be("Submitted");
        (await Error(await c.PutAsJsonAsync($"/api/proforma-invoices/{pi.Id}", Req(1)), HttpStatusCode.BadRequest)).Should().Contain("draft");
        (await Error(await c.DeleteAsync($"/api/proforma-invoices/{pi.Id}"), HttpStatusCode.BadRequest)).Should().Contain("cancel");
        var after = (await c.GetFromJsonAsync<CustomerPoDto>($"/api/customer-pos/{po.Id}"))!;
        after.Lines[0].InvoicedQty.Should().Be(0);
        after.ProformaInvoices.Should().ContainSingle(x => x.Id == pi.Id);
        (await c.GetFromJsonAsync<ProductDto>($"/api/products/{item.Id}"))!.StockQuantity.Should().Be(0);
        var listed = (await c.GetFromJsonAsync<PagedResult<ProformaInvoiceSummaryDto>>($"/api/proforma-invoices?customerPoId={po.Id}"))!;
        listed.Items.Should().ContainSingle().Which.AdvanceAmount.Should().Be(2950m);

        // The P.O. can't be cancelled while it has a live proforma.
        (await Error(await c.PostAsync($"/api/customer-pos/{po.Id}/cancel", null), HttpStatusCode.BadRequest)).Should().Contain("proforma");

        // A User (VRWU) raises and issues one, but can't cancel it.
        var user = await NewUserIn(c, "User");
        var second = await Ok<ProformaInvoiceDto>(await user.PostAsJsonAsync("/api/proforma-invoices", Req(5, 0m)));
        second.Number.Should().Be($"PI/002/{FinancialYear.Label(Today)}");
        second.AdvanceAmount.Should().Be(0m);
        await Ok<ProformaInvoiceDto>(await user.PostAsync($"/api/proforma-invoices/{second.Id}/submit", null));
        (await user.PostAsync($"/api/proforma-invoices/{second.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Other organizations see nothing.
        var other = await NewOrg();
        (await other.GetAsync($"/api/proforma-invoices/{pi.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await Ok<ProformaInvoiceDto>(await c.PostAsync($"/api/proforma-invoices/{pi.Id}/cancel", null))).Status.Should().Be("Cancelled");
        await Ok<ProformaInvoiceDto>(await c.PostAsync($"/api/proforma-invoices/{second.Id}/cancel", null));
        (await Error(await c.PostAsync($"/api/proforma-invoices/{pi.Id}/submit", null), HttpStatusCode.BadRequest)).Should().Contain("cancelled");
        (await Ok<CustomerPoDto>(await c.PostAsync($"/api/customer-pos/{po.Id}/cancel", null))).Status.Should().Be("Cancelled");
    }
}
