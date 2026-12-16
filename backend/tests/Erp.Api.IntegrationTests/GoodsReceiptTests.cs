using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using Erp.Api.Services;
using Erp.Api.Domain;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>Goods Received Notes against authorized purchase orders, and PO short close (ROADMAP.md Phase 1).</summary>
[Collection(ApiCollection.Name)]
public class GoodsReceiptTests(ApiFactory factory)
{
    private const string Pw = "Passw0rd!";
    private static DateOnly Today => TimeProvider.System.BusinessDate();
    private static string Fy => FinancialYear.Label(Today);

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
        (await owner.PostAsJsonAsync("/api/users", new CreateUserRequest(email, role, Pw, role)))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        var c = factory.CreateClient();
        var auth = (await (await c.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, Pw)))
            .Content.ReadFromJsonAsync<AuthResponse>())!;
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return c;
    }

    /// <summary>A PO for 10 × A and 5 × B; authorized unless asked otherwise. LineA / LineB are its line ids.</summary>
    private sealed record Po(HttpClient C, PurchaseOrderDto Order)
    {
        public Guid LineA => Order.Lines[0].Id;
        public Guid LineB => Order.Lines[1].Id;
    }

    private async Task<Po> AuthorizedPo(HttpClient? owner = null, bool authorize = true)
    {
        var c = owner ?? await NewOrg();
        var vendor = (await (await c.PostAsJsonAsync("/api/vendors", new UpsertVendorRequest("Steel Mart"))).Content
            .ReadFromJsonAsync<VendorDto>())!;
        async Task<Guid> Item(string sku)
        {
            var r = await c.PostAsJsonAsync("/api/products", new UpsertProductRequest(sku, "Item " + sku, null, 100, 0, TaxRate: 18));
            r.StatusCode.Should().Be(HttpStatusCode.Created);
            return (await r.Content.ReadFromJsonAsync<ProductDto>())!.Id;
        }
        var a = await Item("A-" + Guid.NewGuid().ToString("N")[..6]);
        var b = await Item("B-" + Guid.NewGuid().ToString("N")[..6]);
        var res = await c.PostAsJsonAsync("/api/purchase-orders", new UpsertPurchaseOrderRequest(vendor.Id, "Purchase", null, null, null,
            null, null, null, 0, 0, 0, 0, [new PurchaseOrderLineRequest(a, 10, 50), new PurchaseOrderLineRequest(b, 5, 80)]));
        res.StatusCode.Should().Be(HttpStatusCode.Created);
        var po = (await res.Content.ReadFromJsonAsync<PurchaseOrderDto>())!;
        if (authorize) (await c.PostAsync($"/api/approvals/purchase-order/{po.Id}/approve", null)).EnsureSuccessStatusCode();
        return new Po(c, po);
    }

    private static UpsertGoodsReceiptRequest Grn(Po p, params (Guid Line, int Qty)[] lines) =>
        new(p.Order.Id, null, "DC-1001", Today, "mh 12 ab 1234", null,
            lines.Select(l => new GoodsReceiptLineRequest(l.Line, l.Qty)).ToList());

    private static async Task<GoodsReceiptDto> Draft(Po p, params (Guid Line, int Qty)[] lines)
    {
        var res = await p.C.PostAsJsonAsync("/api/goods-receipts", Grn(p, lines));
        res.StatusCode.Should().Be(HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<GoodsReceiptDto>())!;
    }

    private static async Task<HttpResponseMessage> Submit(Po p, Guid grn) => await p.C.PostAsync($"/api/goods-receipts/{grn}/submit", null);
    private static async Task<PurchaseOrderDto> Order(Po p) => (await p.C.GetFromJsonAsync<PurchaseOrderDto>($"/api/purchase-orders/{p.Order.Id}"))!;

    [Fact]
    public async Task Receipts_raise_received_quantities_and_complete_the_order()
    {
        var p = await AuthorizedPo();
        (await p.C.GetFromJsonAsync<List<DocumentLinkDto>>("/api/goods-receipts/open-orders"))!
            .Should().ContainSingle(o => o.Id == p.Order.Id && o.Detail == "Steel Mart");

        var first = await Draft(p, (p.LineA, 6));
        first.Number.Should().Be($"GRN/001/{Fy}");
        first.Status.Should().Be("Draft");
        first.VehicleNo.Should().Be("MH 12 AB 1234");
        first.Lines.Single().Should().Match<GoodsReceiptLineDto>(l => l.OrderedQty == 10 && l.ReceivedOnPo == 0 && l.PendingOnPo == 10);
        (await Order(p)).Lines[0].ReceivedQty.Should().Be(0); // a draft changes nothing

        (await Submit(p, first.Id)).StatusCode.Should().Be(HttpStatusCode.OK);
        var afterFirst = await Order(p);
        afterFirst.Lines.Select(l => l.ReceivedQty).Should().Equal(6, 0);
        afterFirst.Status.Should().Be("Pending");

        var second = await Draft(p, (p.LineA, 4), (p.LineB, 5));
        second.Number.Should().Be($"GRN/002/{Fy}");
        var submitted = (await (await Submit(p, second.Id)).Content.ReadFromJsonAsync<GoodsReceiptDto>())!;
        submitted.Status.Should().Be("Submitted");
        submitted.SubmittedAt.Should().NotBeNull();

        var done = await Order(p);
        done.Status.Should().Be("Completed");
        done.ClosedAt.Should().NotBeNull();
        done.Lines.Select(l => l.Pending).Should().Equal(0, 0);
        done.Receipts.Select(r => (r.Number, r.Status, r.Amount)).Should().Equal(
            (first.Number, "Submitted", 6m), (second.Number, "Submitted", 9m));
        (await p.C.GetFromJsonAsync<List<DocumentLinkDto>>("/api/goods-receipts/open-orders"))!.Should().BeEmpty();
        (await p.C.PostAsJsonAsync("/api/goods-receipts", Grn(p, (p.LineA, 1)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task More_than_is_pending_is_refused_on_save_and_again_on_submit()
    {
        var p = await AuthorizedPo();
        (await p.C.PostAsJsonAsync("/api/goods-receipts", Grn(p, (p.LineA, 11)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var one = await Draft(p, (p.LineA, 8));
        var two = await Draft(p, (p.LineA, 8)); // fine as a draft: only 0 received so far
        (await Submit(p, one.Id)).StatusCode.Should().Be(HttpStatusCode.OK);
        var res = await Submit(p, two.Id);
        res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await res.Content.ReadAsStringAsync()).Should().Contain("Only 2 more");
        (await Order(p)).Lines[0].ReceivedQty.Should().Be(8);
    }

    [Fact]
    public async Task Cancelling_a_receipt_reopens_a_completed_order()
    {
        var p = await AuthorizedPo();
        var g = await Draft(p, (p.LineA, 10), (p.LineB, 5));
        await Submit(p, g.Id);
        (await Order(p)).Status.Should().Be("Completed");

        (await p.C.PutAsJsonAsync($"/api/goods-receipts/{g.Id}", Grn(p, (p.LineA, 1)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await p.C.DeleteAsync($"/api/goods-receipts/{g.Id}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var cancel = await p.C.PostAsync($"/api/goods-receipts/{g.Id}/cancel", null);
        cancel.StatusCode.Should().Be(HttpStatusCode.OK);
        (await cancel.Content.ReadFromJsonAsync<GoodsReceiptDto>())!.Status.Should().Be("Cancelled");
        var reopened = await Order(p);
        reopened.Status.Should().Be("Pending");
        reopened.ClosedAt.Should().BeNull();
        reopened.Lines.Select(l => l.ReceivedQty).Should().Equal(0, 0);
        (await p.C.PostAsync($"/api/goods-receipts/{g.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Drafts_are_edited_and_deleted()
    {
        var p = await AuthorizedPo();
        var g = await Draft(p, (p.LineA, 2));
        var put = await p.C.PutAsJsonAsync($"/api/goods-receipts/{g.Id}", Grn(p, (p.LineA, 3), (p.LineB, 1)));
        put.StatusCode.Should().Be(HttpStatusCode.OK);
        var edited = (await put.Content.ReadFromJsonAsync<GoodsReceiptDto>())!;
        edited.Number.Should().Be(g.Number);
        edited.TotalQty.Should().Be(4);
        edited.Lines.Select(l => l.Quantity).Should().Equal(3, 1);

        var list = (await p.C.GetFromJsonAsync<PagedResult<GoodsReceiptSummaryDto>>("/api/goods-receipts?search=dc-1001"))!;
        list.Items.Should().ContainSingle().Which.Should().Match<GoodsReceiptSummaryDto>(s =>
            s.PoNumber == p.Order.Number && s.VendorName == "Steel Mart" && s.TotalQty == 4 && s.LineCount == 2);

        (await p.C.DeleteAsync($"/api/goods-receipts/{g.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await p.C.GetAsync($"/api/goods-receipts/{g.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Only_authorized_open_orders_can_be_received()
    {
        var pending = await AuthorizedPo(authorize: false);
        (await pending.C.PostAsJsonAsync("/api/goods-receipts", Grn(pending, (pending.LineA, 1))))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await pending.C.GetFromJsonAsync<List<DocumentLinkDto>>("/api/goods-receipts/open-orders"))!.Should().BeEmpty();

        var cancelled = await AuthorizedPo();
        (await cancelled.C.PostAsync($"/api/purchase-orders/{cancelled.Order.Id}/cancel", null)).EnsureSuccessStatusCode();
        (await cancelled.C.PostAsJsonAsync("/api/goods-receipts", Grn(cancelled, (cancelled.LineA, 1))))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Invalid_receipts_are_refused()
    {
        var p = await AuthorizedPo();
        var other = await AuthorizedPo(p.C);
        async Task Expect(UpsertGoodsReceiptRequest req, HttpStatusCode code) =>
            (await p.C.PostAsJsonAsync("/api/goods-receipts", req)).StatusCode.Should().Be(code);

        await Expect(Grn(p, (other.LineA, 1)), HttpStatusCode.BadRequest);                 // another order's line
        await Expect(Grn(p, (p.LineA, 1), (p.LineA, 2)), HttpStatusCode.BadRequest);       // same line twice
        await Expect(Grn(p), HttpStatusCode.BadRequest);                                    // no lines
        await Expect(Grn(p, (p.LineA, 0)), HttpStatusCode.BadRequest);
        await Expect(Grn(p, (p.LineA, 1)) with { GrnDate = Today.AddDays(1) }, HttpStatusCode.BadRequest);
        await Expect(Grn(p, (p.LineA, 1)) with { VendorDocDate = Today.AddDays(1) }, HttpStatusCode.BadRequest);
        await Expect(Grn(p, (p.LineA, 1)) with { PurchaseOrderId = Guid.NewGuid() }, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Short_close_needs_a_partial_receipt_and_no_drafts_then_stops_receiving()
    {
        var p = await AuthorizedPo();
        (await p.C.PostAsync($"/api/purchase-orders/{p.Order.Id}/short-close", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var g = await Draft(p, (p.LineA, 4));
        await Submit(p, g.Id);
        var draft = await Draft(p, (p.LineB, 1));
        var blocked = await p.C.PostAsync($"/api/purchase-orders/{p.Order.Id}/short-close", null);
        blocked.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await blocked.Content.ReadAsStringAsync()).Should().Contain(draft.Number);
        (await p.C.PostAsync($"/api/purchase-orders/{p.Order.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await p.C.DeleteAsync($"/api/goods-receipts/{draft.Id}")).EnsureSuccessStatusCode();
        var closed = await p.C.PostAsync($"/api/purchase-orders/{p.Order.Id}/short-close", null);
        closed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await closed.Content.ReadFromJsonAsync<PurchaseOrderDto>())!.Status.Should().Be("Short Closed");
        (await p.C.PostAsJsonAsync("/api/goods-receipts", Grn(p, (p.LineA, 1)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Cancelling the GRN of a short-closed order gives the quantity back but keeps the order closed.
        (await p.C.PostAsync($"/api/goods-receipts/{g.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var after = await Order(p);
        after.Status.Should().Be("Short Closed");
        after.Lines[0].ReceivedQty.Should().Be(0);
    }

    [Fact]
    public async Task Managers_receive_and_submit_but_cannot_cancel_and_users_have_no_access()
    {
        var owner = await NewOrg();
        var p = await AuthorizedPo(owner);
        var manager = await NewUserIn(owner, "Manager");
        var user = await NewUserIn(owner, "User");
        var mp = p with { C = manager };

        var g = await Draft(mp, (p.LineA, 2));
        (await Submit(mp, g.Id)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await manager.PostAsync($"/api/goods-receipts/{g.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await manager.GetFromJsonAsync<GoodsReceiptDto>($"/api/goods-receipts/{g.Id}"))!.CreatedBy.Should().Be("Manager");

        (await user.GetAsync("/api/goods-receipts")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await user.PostAsJsonAsync("/api/goods-receipts", Grn(p, (p.LineA, 1)))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Another_organization_cannot_see_or_receive_against_an_order()
    {
        var p = await AuthorizedPo();
        var g = await Draft(p, (p.LineA, 1));
        var other = await NewOrg();
        (await other.GetAsync($"/api/goods-receipts/{g.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.PostAsync($"/api/goods-receipts/{g.Id}/submit", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.PostAsJsonAsync("/api/goods-receipts", Grn(p, (p.LineA, 1)))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.GetFromJsonAsync<List<DocumentLinkDto>>("/api/goods-receipts/open-orders"))!.Should().BeEmpty();
    }
}
