using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using Erp.Api.Services;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>Labour work on customer material: work order (GRN cum DC) → delivery challan → labour invoice (ROADMAP.md Phase 2).</summary>
[Collection(ApiCollection.Name)]
public class LabourWorkTests(ApiFactory factory)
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

    private sealed record Setup(HttpClient C, ProductDto Casting, ProductDto Shaft, CustomerDto Customer, LabourWorkOrderDto Order);

    /// <summary>A customer's 10 castings (₹40 machining) and 4 shafts (₹25 grinding), 18 % GST, received.</summary>
    private async Task<Setup> ReceivedOrder()
    {
        var c = await NewOrg();
        var casting = await Ok<ProductDto>(await c.PostAsJsonAsync("/api/products",
            new UpsertProductRequest("CUST-C-" + Guid.NewGuid().ToString("N")[..4], "Customer casting", null, 0m, 0)));
        var shaft = await Ok<ProductDto>(await c.PostAsJsonAsync("/api/products",
            new UpsertProductRequest("CUST-S-" + Guid.NewGuid().ToString("N")[..4], "Customer shaft", null, 0m, 0)));
        var customer = await Ok<CustomerDto>(await c.PostAsJsonAsync("/api/customers",
            new UpsertCustomerRequest("Job Co " + Guid.NewGuid().ToString("N")[..4], null, "Pune", "India")));
        var order = await Ok<LabourWorkOrderDto>(await c.PostAsJsonAsync("/api/labour-work-orders", new UpsertLabourWorkOrderRequest(
            customer.Id, null, "JC/DC/77", null, "JC-PO-5", null, null,
            [new LabourWorkOrderLineRequest(casting.Id, "Machining as per drawing", 10, 40m, 18m, "998898"),
             new LabourWorkOrderLineRequest(shaft.Id, "Cylindrical grinding", 4, 25m, 18m, "998898")])));
        order = await Ok<LabourWorkOrderDto>(await c.PostAsync($"/api/labour-work-orders/{order.Id}/submit", null));
        return new Setup(c, casting, shaft, customer, order);
    }

    [Fact]
    public async Task Material_received_goes_back_on_challans_and_the_labour_is_invoiced_without_touching_stock()
    {
        var (c, casting, _, _, order) = await ReceivedOrder();
        order.Should().BeEquivalentTo(new { Status = "Submitted", CustomerDcNo = "JC/DC/77", CustomerPoRef = "JC-PO-5" });
        order.Number.Should().MatchRegex(@"^LW/001/\d{4}-\d{2}$");
        order.Store.Should().NotBeNullOrEmpty("held in the default store");
        (await c.GetFromJsonAsync<ProductDto>($"/api/products/{casting.Id}"))!.StockQuantity.Should().Be(0, "customer material isn't our stock");
        var castingLine = order.Lines.Single(l => l.Sku == casting.Sku);
        var shaftLine = order.Lines.Single(l => l.Sku != casting.Sku);

        // First challan: 6 castings and all 4 shafts.
        UpsertLabourChallanRequest Dc(params (Guid Line, int Qty)[] lines) => new(order.Id, null, "MH12AB1234", null,
            lines.Select(l => new LabourChallanLineRequest(l.Line, l.Qty)).ToList());
        (await Error(await c.PostAsJsonAsync("/api/labour-challans", Dc((castingLine.Id, 11))), HttpStatusCode.BadRequest)).Should().Contain("still with us");
        var dc1 = await Ok<LabourChallanDto>(await c.PostAsJsonAsync("/api/labour-challans", Dc((castingLine.Id, 6), (shaftLine.Id, 4))));
        dc1.Number.Should().MatchRegex(@"^LDC/001/\d{4}-\d{2}$");
        dc1 = await Ok<LabourChallanDto>(await c.PostAsync($"/api/labour-challans/{dc1.Id}/submit", null));
        var after1 = (await c.GetFromJsonAsync<LabourWorkOrderDto>($"/api/labour-work-orders/{order.Id}"))!;
        after1.Status.Should().Be("Submitted");
        after1.Lines.Select(l => l.Pending).Should().Equal(4, 0);
        (await Error(await c.PostAsync($"/api/labour-work-orders/{order.Id}/cancel", null), HttpStatusCode.BadRequest)).Should().Contain(dc1.Number);

        // Second challan returns the rest: the order completes.
        var dc2 = await Ok<LabourChallanDto>(await c.PostAsJsonAsync("/api/labour-challans", Dc((castingLine.Id, 4))));
        await Ok<LabourChallanDto>(await c.PostAsync($"/api/labour-challans/{dc2.Id}/submit", null));
        (await c.GetFromJsonAsync<LabourWorkOrderDto>($"/api/labour-work-orders/{order.Id}"))!.Status.Should().Be("Completed");
        var toInvoice = (await c.GetFromJsonAsync<PagedResult<LabourChallanSummaryDto>>("/api/labour-challans?toInvoice=true"))!;
        toInvoice.Items.Select(x => x.Number).Should().BeEquivalentTo([dc1.Number, dc2.Number]);

        // Invoice the first challan: 6 × 40 + 4 × 25 = 340 + 18 % = 401.20 → 401.
        var ccl = dc1.Lines.Single(l => l.Sku == casting.Sku);
        var scl = dc1.Lines.Single(l => l.Sku != casting.Sku);
        UpsertLabourInvoiceRequest Inv(int castings) => new(dc1.Id, null, null, null,
            [new LabourInvoiceLineRequest(ccl.Id, castings, 40m, 18m), new LabourInvoiceLineRequest(scl.Id, 4, 25m, 18m)]);
        (await Error(await c.PostAsJsonAsync("/api/labour-invoices", Inv(7)), HttpStatusCode.BadRequest)).Should().Contain("left to bill");
        var inv = await Ok<LabourInvoiceDto>(await c.PostAsJsonAsync("/api/labour-invoices", Inv(6)));
        inv.Should().BeEquivalentTo(new { SubTotal = 340m, TaxTotal = 61.2m, GrandTotal = 401m, RoundOff = -0.2m, InterState = false, CustomerDcNo = "JC/DC/77" });
        inv.Number.Should().MatchRegex(@"^LI/001/\d{4}-\d{2}$");
        inv.Lines.Should().AllSatisfy(l => l.SacCode.Should().Be("998898"));
        inv.Lines[0].Process.Should().Be("Machining as per drawing");
        inv = await Ok<LabourInvoiceDto>(await c.PostAsync($"/api/labour-invoices/{inv.Id}/submit", null));
        inv.Status.Should().Be("Submitted");
        (await c.GetFromJsonAsync<PagedResult<LabourChallanSummaryDto>>("/api/labour-challans?toInvoice=true"))!.Items
            .Should().ContainSingle().Which.Number.Should().Be(dc2.Number);

        // The challan can't be cancelled while its invoice is live; cancelling the invoice frees it, and cancelling the challan
        // re-opens the order.
        (await Error(await c.PostAsync($"/api/labour-challans/{dc1.Id}/cancel", null), HttpStatusCode.BadRequest)).Should().Contain(inv.Number);
        await Ok<LabourInvoiceDto>(await c.PostAsync($"/api/labour-invoices/{inv.Id}/cancel", null));
        await Ok<LabourChallanDto>(await c.PostAsync($"/api/labour-challans/{dc1.Id}/cancel", null));
        var reopened = (await c.GetFromJsonAsync<LabourWorkOrderDto>($"/api/labour-work-orders/{order.Id}"))!;
        reopened.Status.Should().Be("Submitted");
        reopened.Lines.Select(l => l.Pending).Should().Equal(6, 4);
        reopened.Challans.Should().HaveCount(2);
        reopened.Invoices.Should().ContainSingle().Which.Status.Should().Be("Cancelled");
        (await c.GetFromJsonAsync<ProductDto>($"/api/products/{casting.Id}"))!.StockQuantity.Should().Be(0);
    }

    [Fact]
    public async Task Drafts_rights_and_tenancy()
    {
        var (c, casting, _, customer, order) = await ReceivedOrder();
        // A draft order can't be returned against; a draft challan can't be invoiced; only drafts are edited or deleted.
        var draft = await Ok<LabourWorkOrderDto>(await c.PostAsJsonAsync("/api/labour-work-orders", new UpsertLabourWorkOrderRequest(
            customer.Id, null, "JC/DC/78", null, null, null, null, [new LabourWorkOrderLineRequest(casting.Id, "Drilling", 2, 10m, 18m, null)])));
        (await Error(await c.PostAsJsonAsync("/api/labour-challans", new UpsertLabourChallanRequest(draft.Id, null, null, null,
            [new LabourChallanLineRequest(draft.Lines[0].Id, 1)])), HttpStatusCode.BadRequest)).Should().Contain("still a draft");
        (await c.DeleteAsync($"/api/labour-work-orders/{draft.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Error(await c.PutAsJsonAsync($"/api/labour-work-orders/{order.Id}", new UpsertLabourWorkOrderRequest(customer.Id, null, "X", null, null,
            null, null, [new LabourWorkOrderLineRequest(casting.Id, "Drilling", 2, 10m, 18m, null)])), HttpStatusCode.BadRequest)).Should().Contain("draft");
        (await Error(await c.PostAsJsonAsync("/api/labour-work-orders", new UpsertLabourWorkOrderRequest(customer.Id,
            TimeProvider.System.BusinessDate().AddDays(1), "X", null, null, null, null,
            [new LabourWorkOrderLineRequest(casting.Id, "Drilling", 2, 10m, 18m, null)])), HttpStatusCode.BadRequest)).Should().Contain("future");

        var dc = await Ok<LabourChallanDto>(await c.PostAsJsonAsync("/api/labour-challans", new UpsertLabourChallanRequest(order.Id, null, null, null,
            [new LabourChallanLineRequest(order.Lines[0].Id, 2)])));
        (await Error(await c.PostAsJsonAsync("/api/labour-invoices", new UpsertLabourInvoiceRequest(dc.Id, null, null, null,
            [new LabourInvoiceLineRequest(dc.Lines[0].Id, 2, 40m, 18m)])), HttpStatusCode.BadRequest)).Should().Contain("still a draft");

        // A User works orders and challans but has no labour invoices; a Manager can't cancel.
        var user = await NewUserIn(c, "User");
        (await user.GetFromJsonAsync<LabourWorkOrderDto>($"/api/labour-work-orders/{order.Id}"))!.Number.Should().Be(order.Number);
        await Ok<LabourChallanDto>(await user.PostAsync($"/api/labour-challans/{dc.Id}/submit", null));
        (await user.GetAsync("/api/labour-invoices")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var manager = await NewUserIn(c, "Manager");
        (await manager.PostAsync($"/api/labour-challans/{dc.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var inv = await Ok<LabourInvoiceDto>(await manager.PostAsJsonAsync("/api/labour-invoices", new UpsertLabourInvoiceRequest(dc.Id, null, null, null,
            [new LabourInvoiceLineRequest(dc.Lines[0].Id, 2, 45m, 12m)])));
        inv.Should().BeEquivalentTo(new { SubTotal = 90m, TaxTotal = 10.8m, GrandTotal = 101m });

        // Other organizations see nothing.
        var other = await NewOrg();
        (await other.GetAsync($"/api/labour-work-orders/{order.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.GetFromJsonAsync<PagedResult<LabourChallanSummaryDto>>("/api/labour-challans"))!.Items.Should().BeEmpty();
    }
}
