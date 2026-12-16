using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using Erp.Api.Services;
using Erp.Api.Domain;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>Subcontract Orders and Challans: material sent to a vendor for a process, processed goods back (ROADMAP.md Phase 1).</summary>
[Collection(ApiCollection.Name)]
public class SubcontractTests(ApiFactory factory)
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

    /// <summary>
    /// 100 × raw material R at 20 in a store, and an authorized Subcontract P.O. for 10 × processed item P at 30
    /// (processing charge).
    /// </summary>
    private sealed record Setup(HttpClient C, PurchaseOrderDto Po, Guid Store, Guid Raw, Guid Processed)
    {
        public Guid PoLine => Po.Lines[0].Id;
    }

    private async Task<Setup> Arrange(HttpClient? owner = null, string poType = "Subcontract", bool approve = true)
    {
        var c = owner ?? await NewOrg();
        var vendor = (await (await c.PostAsJsonAsync("/api/vendors", new UpsertVendorRequest("Shine Platers"))).Content
            .ReadFromJsonAsync<VendorDto>())!;
        async Task<Guid> Item(string sku)
        {
            var r = await c.PostAsJsonAsync("/api/products", new UpsertProductRequest(sku, "Item " + sku, null, 100, 0, TaxRate: 18));
            r.StatusCode.Should().Be(HttpStatusCode.Created);
            return (await r.Content.ReadFromJsonAsync<ProductDto>())!.Id;
        }
        var raw = await Item("R-" + Guid.NewGuid().ToString("N")[..6]);
        var processed = await Item("P-" + Guid.NewGuid().ToString("N")[..6]);
        var st = await c.PostAsJsonAsync("/api/stores", new UpsertStoreRequest("RM" + Guid.NewGuid().ToString("N")[..4], "Raw material store", null));
        st.StatusCode.Should().Be(HttpStatusCode.Created, await st.Content.ReadAsStringAsync());
        var store = (await st.Content.ReadFromJsonAsync<StoreDto>())!.Id;
        var se = await c.PostAsJsonAsync("/api/stock-entries",
            new UpsertStockEntryRequest("Receipt", null, null, store, "opening", [new StockEntryLineRequest(raw, 100, 20)]));
        se.StatusCode.Should().Be(HttpStatusCode.Created, await se.Content.ReadAsStringAsync());
        (await c.PostAsync($"/api/stock-entries/{(await se.Content.ReadFromJsonAsync<StockEntryDto>())!.Id}/submit", null)).EnsureSuccessStatusCode();
        var res = await c.PostAsJsonAsync("/api/purchase-orders", new UpsertPurchaseOrderRequest(vendor.Id, poType, null, null, null,
            null, null, null, 0, 0, 0, 0, [new PurchaseOrderLineRequest(processed, 10, 30)]));
        res.StatusCode.Should().Be(HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        var po = (await res.Content.ReadFromJsonAsync<PurchaseOrderDto>())!;
        if (approve) (await c.PostAsync($"/api/approvals/purchase-order/{po.Id}/approve", null)).EnsureSuccessStatusCode();
        return new Setup(c, po, store, raw, processed);
    }

    private static UpsertSubcontractChallanRequest Challan(Setup s, int qty, Guid? product = null) =>
        new(s.Po.Id, s.Store, null, "ka 01 ab 1234", null, [new SubcontractChallanLineRequest(s.PoLine, product ?? s.Raw, qty, "for plating")]);

    private static async Task<SubcontractChallanDto> Draft(Setup s, int qty)
    {
        var res = await s.C.PostAsJsonAsync("/api/subcontract-challans", Challan(s, qty));
        res.StatusCode.Should().Be(HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<SubcontractChallanDto>())!;
    }

    private static async Task<SubcontractChallanDto> Submit(Setup s, Guid id)
    {
        var res = await s.C.PostAsync($"/api/subcontract-challans/{id}/submit", null);
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<SubcontractChallanDto>())!;
    }

    /// <summary>On hand, from the stock ledger (the product list is cached).</summary>
    private static async Task<int> Stock(Setup s, Guid product) =>
        (await s.C.GetFromJsonAsync<PagedResult<StockLedgerRow>>($"/api/stock/ledger?productId={product}&pageSize=200"))!.Items.Sum(r => r.QtyChange);

    [Fact]
    public async Task Material_goes_out_and_its_value_comes_back_in_the_processed_item()
    {
        var s = await Arrange();
        var draft = await Draft(s, 20);
        draft.Number.Should().Be($"SC/001/{Fy}");
        draft.Status.Should().Be("Draft");
        draft.VehicleNo.Should().Be("KA 01 AB 1234");
        draft.Lines.Should().ContainSingle(l => l.Quantity == 20 && l.InStore == 100 && l.Rate == 0 && l.ForSku == s.Po.Lines[0].Sku);
        (await Stock(s, s.Raw)).Should().Be(100, "a draft moves nothing");

        var sent = await Submit(s, draft.Id);
        sent.Status.Should().Be("Submitted");
        sent.TotalValue.Should().Be(400);
        sent.Lines[0].Rate.Should().Be(20);
        (await Stock(s, s.Raw)).Should().Be(80);
        var ledger = (await s.C.GetFromJsonAsync<PagedResult<StockLedgerRow>>($"/api/stock/ledger?productId={s.Raw}&pageSize=200"))!.Items;
        ledger.Should().Contain(r => r.VoucherType == "Subcontract Challan" && r.VoucherNo == sent.Number && r.QtyChange == -20);

        var order = (await s.C.GetFromJsonAsync<SubcontractOrderDto>($"/api/subcontract-orders/{s.Po.Id}"))!;
        order.MaterialValue.Should().Be(400);
        order.CanSendMaterial.Should().BeTrue();
        order.Lines.Should().ContainSingle(l => l.Rate == 30 && l.MaterialRate == 40 && l.Pending == 10);
        order.Lines[0].Materials.Should().ContainSingle(m => m.ProductId == s.Raw && m.SentQty == 20 && m.Value == 400);
        order.Challans.Should().ContainSingle(c => c.Id == sent.Id && c.Amount == 400);
        var list = (await s.C.GetFromJsonAsync<PagedResult<SubcontractOrderSummaryDto>>("/api/subcontract-orders?open=true"))!.Items;
        list.Should().ContainSingle(o => o.Id == s.Po.Id && o.MaterialValue == 400 && o.ChallanCount == 1 && o.OrderedQty == 10);

        // Processed goods come back: GRN → inspection → SCN at processing 30 + material 400 / 10 = 70.
        var g = await s.C.PostAsJsonAsync("/api/goods-receipts", new UpsertGoodsReceiptRequest(s.Po.Id, null, "DC-9", Today, null, null,
            [new GoodsReceiptLineRequest(s.PoLine, 10)]));
        g.StatusCode.Should().Be(HttpStatusCode.Created, await g.Content.ReadAsStringAsync());
        var grn = (await g.Content.ReadFromJsonAsync<GoodsReceiptDto>())!;
        (await s.C.PostAsync($"/api/goods-receipts/{grn.Id}/submit", null)).EnsureSuccessStatusCode();
        grn = (await s.C.GetFromJsonAsync<GoodsReceiptDto>($"/api/goods-receipts/{grn.Id}"))!;
        (await s.C.PutAsJsonAsync($"/api/incoming-inspections/{grn.Id}",
            new RecordInspectionRequest(null, [new InspectionLineRequest(grn.Lines[0].Id, 10, 0, null)]))).EnsureSuccessStatusCode();
        var lines = (await s.C.GetFromJsonAsync<List<CreditableLineDto>>($"/api/store-credit-notes/receipt-lines/{grn.Id}"))!;
        lines.Should().ContainSingle(l => l.Rate == 70);
        var scn = await s.C.PostAsJsonAsync("/api/store-credit-notes",
            new UpsertStoreCreditNoteRequest(grn.Id, s.Store, null, null, [new StoreCreditNoteLineRequest(grn.Lines[0].Id, 10)]));
        scn.StatusCode.Should().Be(HttpStatusCode.Created, await scn.Content.ReadAsStringAsync());
        var scnId = (await scn.Content.ReadFromJsonAsync<StoreCreditNoteDto>())!.Id;
        var submitted = await s.C.PostAsync($"/api/store-credit-notes/{scnId}/submit", null);
        submitted.StatusCode.Should().Be(HttpStatusCode.OK, await submitted.Content.ReadAsStringAsync());
        (await submitted.Content.ReadFromJsonAsync<StoreCreditNoteDto>())!.TotalValue.Should().Be(700);
        (await Stock(s, s.Processed)).Should().Be(10);

        // The material is in the processed item's value now: the challan can't be undone.
        var cancel = await s.C.PostAsync($"/api/subcontract-challans/{sent.Id}/cancel", null);
        cancel.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await cancel.Content.ReadAsStringAsync()).Should().Contain("received back");
        (await s.C.GetFromJsonAsync<SubcontractOrderDto>($"/api/subcontract-orders/{s.Po.Id}"))!.CanSendMaterial.Should().BeFalse("all received");
    }

    [Fact]
    public async Task Challans_need_an_open_subcontract_order_and_stock()
    {
        var c = await NewOrg();
        var purchase = await Arrange(c, poType: "Purchase");
        (await c.PostAsJsonAsync("/api/subcontract-challans", Challan(purchase, 5))).StatusCode.Should().Be(HttpStatusCode.BadRequest,
            "not a subcontract order");
        (await c.GetFromJsonAsync<PagedResult<SubcontractOrderSummaryDto>>("/api/subcontract-orders"))!.Items
            .Should().NotContain(o => o.Id == purchase.Po.Id);
        (await c.GetAsync($"/api/subcontract-orders/{purchase.Po.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var pending = await Arrange(c, approve: false);
        (await c.PostAsJsonAsync("/api/subcontract-challans", Challan(pending, 5))).StatusCode.Should().Be(HttpStatusCode.BadRequest,
            "not authorized yet");
        (await c.GetFromJsonAsync<PagedResult<SubcontractOrderSummaryDto>>("/api/subcontract-orders?open=true"))!.Items
            .Should().NotContain(o => o.Id == pending.Po.Id);

        var s = await Arrange(c);
        var wrongLine = Challan(s, 5) with { Lines = [new SubcontractChallanLineRequest(purchase.PoLine, s.Raw, 5, null)] };
        (await c.PostAsJsonAsync("/api/subcontract-challans", wrongLine)).StatusCode.Should().Be(HttpStatusCode.BadRequest,
            "a line of another order");

        var tooMuch = await Draft(s, 150);
        var res = await c.PostAsync($"/api/subcontract-challans/{tooMuch.Id}/submit", null);
        res.StatusCode.Should().Be(HttpStatusCode.BadRequest, "only 100 in the store");
        (await c.GetFromJsonAsync<SubcontractChallanDto>($"/api/subcontract-challans/{tooMuch.Id}"))!.Status.Should().Be("Draft");
        (await Stock(s, s.Raw)).Should().Be(100);

        var edited = await c.PutAsJsonAsync($"/api/subcontract-challans/{tooMuch.Id}", Challan(s, 30));
        edited.StatusCode.Should().Be(HttpStatusCode.OK, await edited.Content.ReadAsStringAsync());
        (await edited.Content.ReadFromJsonAsync<SubcontractChallanDto>())!.TotalQty.Should().Be(30);
        (await c.DeleteAsync($"/api/subcontract-challans/{tooMuch.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await c.GetAsync($"/api/subcontract-challans/{tooMuch.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Cancelling_puts_the_material_back_and_frees_the_order()
    {
        var s = await Arrange();
        var draft = await Draft(s, 25);
        var cancelPo = await s.C.PostAsync($"/api/purchase-orders/{s.Po.Id}/cancel", null);
        cancelPo.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await cancelPo.Content.ReadAsStringAsync()).Should().Contain(draft.Number);

        var sent = await Submit(s, draft.Id);
        (await s.C.DeleteAsync($"/api/subcontract-challans/{sent.Id}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await s.C.PutAsJsonAsync($"/api/subcontract-challans/{sent.Id}", Challan(s, 5))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        cancelPo = await s.C.PostAsync($"/api/purchase-orders/{s.Po.Id}/cancel", null);
        cancelPo.StatusCode.Should().Be(HttpStatusCode.BadRequest, "material is at the vendor");
        (await cancelPo.Content.ReadAsStringAsync()).Should().Contain("cancel it first");
        (await Stock(s, s.Raw)).Should().Be(75);

        var res = await s.C.PostAsync($"/api/subcontract-challans/{sent.Id}/cancel", null);
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        (await res.Content.ReadFromJsonAsync<SubcontractChallanDto>())!.Status.Should().Be("Cancelled");
        (await Stock(s, s.Raw)).Should().Be(100);
        (await s.C.GetFromJsonAsync<SubcontractOrderDto>($"/api/subcontract-orders/{s.Po.Id}"))!.MaterialValue.Should().Be(0);
        (await s.C.PostAsync($"/api/subcontract-challans/{sent.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await s.C.PostAsync($"/api/purchase-orders/{s.Po.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await s.C.PostAsJsonAsync("/api/subcontract-challans", Challan(s, 5))).StatusCode.Should().Be(HttpStatusCode.BadRequest,
            "the order is cancelled");
    }

    [Fact]
    public async Task Rights_follow_the_subcontract_pages()
    {
        var s = await Arrange();
        var user = await NewUserIn(s.C, "User");
        (await user.GetAsync("/api/subcontract-orders")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await user.GetAsync("/api/subcontract-challans")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await user.PostAsJsonAsync("/api/subcontract-challans", Challan(s, 5))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var manager = await NewUserIn(s.C, "Manager");
        var res = await manager.PostAsJsonAsync("/api/subcontract-challans", Challan(s, 5));
        res.StatusCode.Should().Be(HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        var id = (await res.Content.ReadFromJsonAsync<SubcontractChallanDto>())!.Id;
        (await manager.PostAsync($"/api/subcontract-challans/{id}/submit", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await manager.PostAsync($"/api/subcontract-challans/{id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await manager.GetAsync($"/api/subcontract-orders/{s.Po.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);

        // Another organization sees nothing.
        var other = await NewOrg();
        (await other.GetAsync($"/api/subcontract-challans/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.GetAsync($"/api/subcontract-orders/{s.Po.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
