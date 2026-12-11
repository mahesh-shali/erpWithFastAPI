using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>
/// Delivery Challan → Tax Invoice (ROADMAP.md Phase 2): the challan moves the stock and raises the P.O.'s dispatched
/// quantity; the invoice made from it moves nothing; a direct P.O. invoice dispatches and invoices at once.
/// </summary>
[Collection(ApiCollection.Name)]
public class DeliveryChallanTests(ApiFactory factory)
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

    private sealed record Setup(HttpClient C, Guid Store, ProductDto A, ProductDto B, CustomerPoDto Po);

    /// <summary>A confirmed P.O. for 10 × A (rate 200) and 5 × B (rate 300); 20 of each in the main store at 50 and 60.</summary>
    private async Task<Setup> Arrange()
    {
        var c = await NewOrg();
        var store = (await c.GetFromJsonAsync<List<StoreDto>>("/api/stores"))!.Single(s => s.IsDefault).Id;
        async Task<ProductDto> Item(string sku, decimal rate)
        {
            var p = await Ok<ProductDto>(await c.PostAsJsonAsync("/api/products",
                new UpsertProductRequest(sku + Guid.NewGuid().ToString("N")[..5], "Item " + sku, null, 100m, 0, TaxRate: 18m)));
            var e = await Ok<StockEntryDto>(await c.PostAsJsonAsync("/api/stock-entries",
                new UpsertStockEntryRequest("Receipt", null, null, store, null, [new StockEntryLineRequest(p.Id, 20, rate)])));
            await Ok<StockEntryDto>(await c.PostAsync($"/api/stock-entries/{e.Id}/submit", null));
            return p;
        }
        var a = await Item("DCA-", 50m);
        var b = await Item("DCB-", 60m);
        var cust = await Ok<CustomerDto>(await c.PostAsJsonAsync("/api/customers",
            new UpsertCustomerRequest("Acme " + Guid.NewGuid().ToString("N")[..4], null, null, null)));
        var po = await Ok<CustomerPoDto>(await c.PostAsJsonAsync("/api/customer-pos", new UpsertCustomerPoRequest(cust.Id,
            "PO-" + Guid.NewGuid().ToString("N")[..6], null, null, null,
            [new CustomerPoLineRequest(a.Id, 10, 200m), new CustomerPoLineRequest(b.Id, 5, 300m)])));
        await Ok<ApprovalResultDto>(await c.PostAsync($"/api/approvals/customer-po/{po.Id}/approve", null));
        po = (await c.GetFromJsonAsync<CustomerPoDto>($"/api/customer-pos/{po.Id}"))!;
        return new Setup(c, store, a, b, po);
    }

    private static UpsertDeliveryChallanRequest DcReq(Setup s, params (int Line, int Qty)[] lines) =>
        new(s.Po.Id, s.Store, null, "mh12 ab 1234", "Fast Roadways", null, null,
            lines.Select(l => new DeliveryChallanLineRequest(s.Po.Lines[l.Line].Id, l.Qty)).ToList());

    private static async Task<DeliveryChallanDto> SubmittedDc(Setup s, params (int Line, int Qty)[] lines)
    {
        var dc = await Ok<DeliveryChallanDto>(await s.C.PostAsJsonAsync("/api/delivery-challans", DcReq(s, lines)));
        return await Ok<DeliveryChallanDto>(await s.C.PostAsync($"/api/delivery-challans/{dc.Id}/submit", null));
    }

    private static Task<HttpResponseMessage> InvoiceFromDc(Setup s, DeliveryChallanDto dc, params (int Line, int Qty)[] lines) =>
        s.C.PostAsJsonAsync("/api/sales-invoices", new UpsertSalesInvoiceRequest(null, null, null, null, Guid.Empty, null, null,
            lines.Select(l => new SalesInvoiceLineRequest(null, null, l.Qty, dc.Lines[l.Line].Rate,
                DeliveryChallanLineId: dc.Lines[l.Line].Id)).ToList(), dc.Id));

    private static Task<HttpResponseMessage> DirectInvoice(Setup s, int line, int qty) =>
        s.C.PostAsJsonAsync("/api/sales-invoices", new UpsertSalesInvoiceRequest(null, s.Po.Id, null, null, s.Store, null, null,
            [new SalesInvoiceLineRequest(s.Po.Lines[line].Id, null, qty, s.Po.Lines[line].Rate)]));

    private static async Task<SalesInvoiceDto> Submit(HttpClient c, HttpResponseMessage created)
    {
        var inv = await Ok<SalesInvoiceDto>(created);
        return await Ok<SalesInvoiceDto>(await c.PostAsync($"/api/sales-invoices/{inv.Id}/submit", null));
    }

    private static async Task<StockDetailsRow> Stock(HttpClient c, Guid product) =>
        (await c.GetFromJsonAsync<StockItemDetailsDto>($"/api/stock/details/{product}"))!.Summary;

    private static async Task<CustomerPoDto> Po(Setup s) => (await s.C.GetFromJsonAsync<CustomerPoDto>($"/api/customer-pos/{s.Po.Id}"))!;

    [Fact]
    public async Task A_challan_dispatches_and_the_invoice_bills_it_without_moving_stock()
    {
        var s = await Arrange();
        var c = s.C;
        var draft = await Ok<DeliveryChallanDto>(await c.PostAsJsonAsync("/api/delivery-challans", DcReq(s, (0, 6), (1, 5))));
        draft.Should().BeEquivalentTo(new { Status = "Draft", VehicleNo = "MH12 AB 1234", TotalQty = 11, ToInvoice = 0, PoNumber = s.Po.Number });
        draft.Number.Should().MatchRegex(@"^DC/001/\d{4}-\d{2}$");
        (await Stock(c, s.A.Id)).OnHand.Should().Be(20);   // a draft moves nothing

        var dc = await Ok<DeliveryChallanDto>(await c.PostAsync($"/api/delivery-challans/{draft.Id}/submit", null));
        dc.Should().BeEquivalentTo(new { Status = "Submitted", TotalValue = 6 * 50m + 5 * 60m, ToInvoice = 11 });
        dc.Lines.Select(l => (l.CostRate, l.Rate, l.ToInvoice)).Should().Equal((50m, 200m, 6), (60m, 300m, 5));
        (await Stock(c, s.A.Id)).Should().BeEquivalentTo(new { OnHand = 14, Committed = 4 });
        (await Stock(c, s.B.Id)).Should().BeEquivalentTo(new { OnHand = 15, Committed = 0 });
        var po = await Po(s);
        po.Lines.Select(l => (l.DispatchedQty, l.ToDispatch, l.InvoicedQty)).Should().Equal((6, 4, 0), (5, 0, 0));
        po.DeliveryChallans.Should().ContainSingle(d => d.Id == dc.Id && d.Status == "Submitted");
        (await c.GetFromJsonAsync<PagedResult<DeliveryChallanSummaryDto>>("/api/delivery-challans?toInvoice=true"))!.Items
            .Should().ContainSingle(d => d.Id == dc.Id && d.ToInvoice == 11);

        // Over-dispatch and over-invoicing are refused; a direct invoice can only take what no challan has dispatched.
        (await Error(await c.PostAsJsonAsync("/api/delivery-challans", DcReq(s, (1, 1))), HttpStatusCode.BadRequest)).Should().Contain("left to dispatch");
        (await Error(await DirectInvoice(s, 0, 5), HttpStatusCode.BadRequest)).Should().Contain("Only 4 left");

        // Invoice part of the challan: no stock moves, cost comes from the challan.
        var inv1 = await Submit(c, await InvoiceFromDc(s, dc, (0, 4), (1, 5)));
        inv1.Should().BeEquivalentTo(new { DeliveryChallanId = dc.Id, DeliveryChallanNumber = dc.Number, CustomerPoId = s.Po.Id,
            StoreId = s.Store, CostOfGoods = 4 * 50m + 5 * 60m });
        inv1.Lines.Select(l => l.DeliveryChallanLineId).Should().Equal(dc.Lines[0].Id, dc.Lines[1].Id);
        (await Stock(c, s.A.Id)).OnHand.Should().Be(14);
        (await c.GetFromJsonAsync<DeliveryChallanDto>($"/api/delivery-challans/{dc.Id}"))!.Should().BeEquivalentTo(new { ToInvoice = 2 });
        (await Error(await c.PostAsync($"/api/delivery-challans/{dc.Id}/cancel", null), HttpStatusCode.BadRequest)).Should().Contain("invoiced");
        (await Error(await InvoiceFromDc(s, dc, (0, 3)), HttpStatusCode.BadRequest)).Should().Contain("Only 2 left");

        await Submit(c, await InvoiceFromDc(s, dc, (0, 2)));
        (await c.GetFromJsonAsync<PagedResult<DeliveryChallanSummaryDto>>("/api/delivery-challans?toInvoice=true"))!.Items.Should().BeEmpty();

        // The rest goes on a direct invoice: it moves stock and dispatches as it invoices; the P.O. completes.
        var direct = await Submit(c, await DirectInvoice(s, 0, 4));
        (await Stock(c, s.A.Id)).Should().BeEquivalentTo(new { OnHand = 10, Committed = 0 });
        po = await Po(s);
        po.Status.Should().Be("Completed");
        po.Lines.Select(l => (l.DispatchedQty, l.InvoicedQty)).Should().Equal((10, 10), (5, 5));

        // Cancelling it puts back stock, dispatched and invoiced quantities.
        await Ok<SalesInvoiceDto>(await c.PostAsync($"/api/sales-invoices/{direct.Id}/cancel", null));
        (await Stock(c, s.A.Id)).Should().BeEquivalentTo(new { OnHand = 14, Committed = 4 });
        po = await Po(s);
        po.Status.Should().Be("Confirmed");
        po.Lines[0].Should().BeEquivalentTo(new { DispatchedQty = 6, InvoicedQty = 6 });
    }

    [Fact]
    public async Task Cancelling_a_challan_returns_the_goods_and_blocks_while_invoices_or_a_po_cancel_depend_on_it()
    {
        var s = await Arrange();
        var c = s.C;
        var dc = await SubmittedDc(s, (0, 3));
        (await Error(await c.PostAsync($"/api/customer-pos/{s.Po.Id}/cancel", null), HttpStatusCode.BadRequest))
            .Should().Contain("delivery challans");

        var draftInv = await Ok<SalesInvoiceDto>(await InvoiceFromDc(s, dc, (0, 3)));
        (await Error(await c.PostAsync($"/api/delivery-challans/{dc.Id}/cancel", null), HttpStatusCode.BadRequest)).Should().Contain("draft invoice");
        (await c.DeleteAsync($"/api/sales-invoices/{draftInv.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var cancelled = await Ok<DeliveryChallanDto>(await c.PostAsync($"/api/delivery-challans/{dc.Id}/cancel", null));
        cancelled.Status.Should().Be("Cancelled");
        (await Stock(c, s.A.Id)).Should().BeEquivalentTo(new { OnHand = 20, Committed = 10 });
        (await Po(s)).Lines[0].DispatchedQty.Should().Be(0);
        (await Error(await InvoiceFromDc(s, dc, (0, 1)), HttpStatusCode.BadRequest)).Should().Contain("cancelled");
        var ledger = (await c.GetFromJsonAsync<PagedResult<StockLedgerRow>>($"/api/stock/ledger?productId={s.A.Id}"))!.Items;
        ledger.Where(r => r.VoucherType == "Delivery Challan").Select(r => r.QtyChange).Should().BeEquivalentTo([-3, 3]);

        // A draft can be edited and deleted; a submitted or cancelled one can't.
        var draft = await Ok<DeliveryChallanDto>(await c.PostAsJsonAsync("/api/delivery-challans", DcReq(s, (0, 1))));
        (await Ok<DeliveryChallanDto>(await c.PutAsJsonAsync($"/api/delivery-challans/{draft.Id}", DcReq(s, (0, 2), (1, 1))))).TotalQty.Should().Be(3);
        (await c.DeleteAsync($"/api/delivery-challans/{draft.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Error(await c.PutAsJsonAsync($"/api/delivery-challans/{dc.Id}", DcReq(s, (0, 1))), HttpStatusCode.BadRequest)).Should().Contain("can't be edited");

        (await c.PostAsync($"/api/customer-pos/{s.Po.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Challans_need_a_confirmed_po_the_page_rights_and_stay_inside_the_organization()
    {
        var s = await Arrange();
        var c = s.C;
        var cust = s.Po.CustomerId;
        var draftPo = await Ok<CustomerPoDto>(await c.PostAsJsonAsync("/api/customer-pos", new UpsertCustomerPoRequest(cust, "UNAPPROVED", null,
            null, null, [new CustomerPoLineRequest(s.A.Id, 1, 10m)])));
        (await Error(await c.PostAsJsonAsync("/api/delivery-challans", new UpsertDeliveryChallanRequest(draftPo.Id, s.Store, null, null, null, null,
            null, [new DeliveryChallanLineRequest(draftPo.Lines[0].Id, 1)])), HttpStatusCode.BadRequest)).Should().Contain("confirmed");
        (await Error(await c.PostAsJsonAsync("/api/delivery-challans", new UpsertDeliveryChallanRequest(s.Po.Id, s.Store, null, null, null, null,
            null, [new DeliveryChallanLineRequest(draftPo.Lines[0].Id, 1)])), HttpStatusCode.BadRequest)).Should().Contain("line of P.O.");

        // Not enough in the store: submit is refused and nothing changes.
        var big = await Ok<DeliveryChallanDto>(await c.PostAsJsonAsync("/api/delivery-challans", DcReq(s, (0, 10))));
        var shop = await Ok<StoreDto>(await c.PostAsJsonAsync("/api/stores", new UpsertStoreRequest("SHOP" + Guid.NewGuid().ToString("N")[..4], "Shop", null, true)));
        var empty = await Ok<DeliveryChallanDto>(await c.PutAsJsonAsync($"/api/delivery-challans/{big.Id}",
            DcReq(s, (0, 10)) with { StoreId = shop.Id }));
        (await c.PostAsync($"/api/delivery-challans/{empty.Id}/submit", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Po(s)).Lines[0].DispatchedQty.Should().Be(0);

        // User: may raise and submit challans (VRWU) but not cancel them.
        var user = await NewUserIn(c, "User");
        var mine = await Ok<DeliveryChallanDto>(await user.PostAsJsonAsync("/api/delivery-challans", DcReq(s, (1, 2))));
        await Ok<DeliveryChallanDto>(await user.PostAsync($"/api/delivery-challans/{mine.Id}/submit", null));
        (await user.PostAsync($"/api/delivery-challans/{mine.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Another organization sees nothing.
        var other = await NewOrg();
        (await other.GetAsync($"/api/delivery-challans/{mine.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.GetFromJsonAsync<PagedResult<DeliveryChallanSummaryDto>>("/api/delivery-challans"))!.Items.Should().BeEmpty();
        (await other.PostAsync($"/api/delivery-challans/{mine.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
