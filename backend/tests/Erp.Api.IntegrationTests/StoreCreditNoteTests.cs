using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using Erp.Api.Services;
using Erp.Api.Domain;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>Incoming inspection of GRNs and Store Credit Notes taking accepted material into stores (ROADMAP.md Phase 1).</summary>
[Collection(ApiCollection.Name)]
public class StoreCreditNoteTests(ApiFactory factory)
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

    /// <summary>A submitted GRN of 10 × A (PO rate 50 less 10 % = 45) and 5 × B (rate 80), and a store to credit into.</summary>
    private sealed record Setup(HttpClient C, Guid PoId, GoodsReceiptDto Grn, Guid Store, Guid ProductA, Guid ProductB)
    {
        public Guid LineA => Grn.Lines[0].Id;
        public Guid LineB => Grn.Lines[1].Id;
    }

    private async Task<Setup> SubmittedGrn(HttpClient? owner = null)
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
            null, null, null, 0, 0, 0, 0, [new PurchaseOrderLineRequest(a, 10, 50, 10), new PurchaseOrderLineRequest(b, 5, 80)]));
        res.StatusCode.Should().Be(HttpStatusCode.Created);
        var po = (await res.Content.ReadFromJsonAsync<PurchaseOrderDto>())!;
        (await c.PostAsync($"/api/approvals/purchase-order/{po.Id}/approve", null)).EnsureSuccessStatusCode();
        var g = await c.PostAsJsonAsync("/api/goods-receipts", new UpsertGoodsReceiptRequest(po.Id, null, "DC-1", Today, null, null,
            [new GoodsReceiptLineRequest(po.Lines[0].Id, 10), new GoodsReceiptLineRequest(po.Lines[1].Id, 5)]));
        g.StatusCode.Should().Be(HttpStatusCode.Created, await g.Content.ReadAsStringAsync());
        var grn = (await g.Content.ReadFromJsonAsync<GoodsReceiptDto>())!;
        (await c.PostAsync($"/api/goods-receipts/{grn.Id}/submit", null)).EnsureSuccessStatusCode();
        grn = (await c.GetFromJsonAsync<GoodsReceiptDto>($"/api/goods-receipts/{grn.Id}"))!;
        var st = await c.PostAsJsonAsync("/api/stores", new UpsertStoreRequest("RM" + Guid.NewGuid().ToString("N")[..4], "Raw material store", null));
        st.StatusCode.Should().Be(HttpStatusCode.Created, await st.Content.ReadAsStringAsync());
        var store = (await st.Content.ReadFromJsonAsync<StoreDto>())!.Id;
        return new Setup(c, po.Id, grn, store, a, b);
    }

    private static RecordInspectionRequest Inspection(Setup s, int acceptedA, int acceptedB, string? reason = "Dents") =>
        new("Checked against drawing", [
            new InspectionLineRequest(s.LineA, acceptedA, 10 - acceptedA, reason),
            new InspectionLineRequest(s.LineB, acceptedB, 5 - acceptedB, reason)]);

    private static async Task<HttpResponseMessage> Inspect(Setup s, RecordInspectionRequest req) =>
        await s.C.PutAsJsonAsync($"/api/incoming-inspections/{s.Grn.Id}", req);

    private static UpsertStoreCreditNoteRequest Scn(Setup s, params (Guid Line, int Qty)[] lines) =>
        new(s.Grn.Id, s.Store, null, null, lines.Select(l => new StoreCreditNoteLineRequest(l.Line, l.Qty)).ToList());

    private static async Task<StoreCreditNoteDto> Draft(Setup s, params (Guid Line, int Qty)[] lines)
    {
        var res = await s.C.PostAsJsonAsync("/api/store-credit-notes", Scn(s, lines));
        res.StatusCode.Should().Be(HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<StoreCreditNoteDto>())!;
    }

    /// <summary>On hand, from the stock ledger (the product list is cached).</summary>
    private static async Task<int> Stock(Setup s, Guid product) =>
        (await s.C.GetFromJsonAsync<PagedResult<StockLedgerRow>>($"/api/stock/ledger?productId={product}&pageSize=200"))!.Items.Sum(r => r.QtyChange);

    [Fact]
    public async Task Inspection_records_accepted_and_rejected_quantities()
    {
        var s = await SubmittedGrn();
        (await s.C.GetFromJsonAsync<PagedResult<GoodsReceiptSummaryDto>>("/api/incoming-inspections?status=Pending"))!
            .Items.Should().ContainSingle(g => g.Id == s.Grn.Id);

        var res = await Inspect(s, Inspection(s, 8, 5));
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        var g = (await res.Content.ReadFromJsonAsync<GoodsReceiptDto>())!;
        g.InspectionStatus.Should().Be("Inspected");
        g.InspectedBy.Should().Be("Owner");
        g.InspectedAt.Should().NotBeNull();
        g.InspectionRemarks.Should().Be("Checked against drawing");
        g.Lines.Select(l => (l.AcceptedQty, l.RejectedQty, l.RejectionReason)).Should().Equal((8, 2, "Dents"), (5, 0, null));

        var inspected = (await s.C.GetFromJsonAsync<PagedResult<GoodsReceiptSummaryDto>>("/api/incoming-inspections?status=Inspected"))!.Items;
        inspected.Should().ContainSingle(x => x.Id == s.Grn.Id && x.AcceptedQty == 13 && x.RejectedQty == 2);
        (await s.C.GetFromJsonAsync<PagedResult<GoodsReceiptSummaryDto>>("/api/incoming-inspections?status=Pending"))!.Items.Should().BeEmpty();

        // Until a store credit note is raised the result can be corrected.
        (await Inspect(s, Inspection(s, 10, 5))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Invalid_inspections_are_refused()
    {
        var s = await SubmittedGrn();
        async Task Refused(RecordInspectionRequest req, string because) =>
            (await Inspect(s, req)).StatusCode.Should().Be(HttpStatusCode.BadRequest, because);

        await Refused(new(null, [new(s.LineA, 7, 2), new(s.LineB, 5, 0)]), "accepted + rejected must equal the received quantity");
        await Refused(Inspection(s, 8, 5, reason: null), "a rejection needs a reason");
        await Refused(new(null, [new(s.LineA, 10, 0)]), "every line needs a result");
        await Refused(new(null, [new(s.LineA, 10, 0), new(s.LineB, 5, 0), new(Guid.NewGuid(), 1, 0)]), "a line of another GRN");

        (await s.C.PutAsJsonAsync($"/api/incoming-inspections/{Guid.NewGuid()}", Inspection(s, 10, 5)))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Credit_note_takes_accepted_material_into_stock_at_the_po_rate_after_discount()
    {
        var s = await SubmittedGrn();
        // Not inspected yet: nothing to credit.
        (await s.C.GetFromJsonAsync<List<CreditableReceiptDto>>("/api/store-credit-notes/open-receipts"))!.Should().BeEmpty();
        (await s.C.PostAsJsonAsync("/api/store-credit-notes", Scn(s, (s.LineA, 1)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await Inspect(s, Inspection(s, 8, 5))).EnsureSuccessStatusCode();
        (await s.C.GetFromJsonAsync<List<CreditableReceiptDto>>("/api/store-credit-notes/open-receipts"))!
            .Should().ContainSingle(r => r.Id == s.Grn.Id && r.PendingQty == 13 && r.VendorName == "Steel Mart");
        var lines = (await s.C.GetFromJsonAsync<List<CreditableLineDto>>($"/api/store-credit-notes/receipt-lines/{s.Grn.Id}"))!;
        lines.Select(l => (l.PendingQty, l.Rate)).Should().Equal((8, 45m), (5, 80m));

        // More than accepted is refused.
        (await s.C.PostAsJsonAsync("/api/store-credit-notes", Scn(s, (s.LineA, 9)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var first = await Draft(s, (s.LineA, 6));
        first.Number.Should().Be($"SCN/001/{Fy}");
        first.Status.Should().Be("Draft");
        first.TotalValue.Should().Be(270m);
        (await Stock(s, s.ProductA)).Should().Be(0); // a draft moves nothing

        var submitted = (await (await s.C.PostAsync($"/api/store-credit-notes/{first.Id}/submit", null)).Content
            .ReadFromJsonAsync<StoreCreditNoteDto>())!;
        submitted.Status.Should().Be("Submitted");
        submitted.TotalValue.Should().Be(270m);
        submitted.Lines.Single().Should().Match<StoreCreditNoteLineDto>(l => l.CreditedQty == 6 && l.PendingQty == 2 && l.Rate == 45m);
        (await Stock(s, s.ProductA)).Should().Be(6);
        var ledger = (await s.C.GetFromJsonAsync<PagedResult<StockLedgerRow>>($"/api/stock/ledger?productId={s.ProductA}"))!.Items;
        ledger.Should().ContainSingle(r => r.VoucherType == "Store Credit Note" && r.VoucherNo == first.Number && r.QtyChange == 6 && r.Rate == 45m);

        var second = await Draft(s, (s.LineA, 2), (s.LineB, 5));
        second.Number.Should().Be($"SCN/002/{Fy}");
        (await s.C.PostAsync($"/api/store-credit-notes/{second.Id}/submit", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Stock(s, s.ProductA)).Should().Be(8);
        (await Stock(s, s.ProductB)).Should().Be(5);
        (await s.C.GetFromJsonAsync<List<CreditableReceiptDto>>("/api/store-credit-notes/open-receipts"))!.Should().BeEmpty();

        var grn = (await s.C.GetFromJsonAsync<GoodsReceiptDto>($"/api/goods-receipts/{s.Grn.Id}"))!;
        grn.Lines.Select(l => l.CreditedQty).Should().Equal(8, 5);
        grn.CreditNotes.Select(n => (n.Number, n.Status, n.Amount)).Should().Equal(
            (first.Number, "Submitted", 270m), (second.Number, "Submitted", 490m));
        var list = (await s.C.GetFromJsonAsync<PagedResult<StoreCreditNoteSummaryDto>>($"/api/store-credit-notes?goodsReceiptId={s.Grn.Id}"))!;
        list.Items.Should().HaveCount(2);
    }

    [Fact]
    public async Task Cancelling_reverses_the_stock_and_frees_the_quantity()
    {
        var s = await SubmittedGrn();
        (await Inspect(s, Inspection(s, 10, 5))).EnsureSuccessStatusCode();
        var scn = await Draft(s, (s.LineA, 10), (s.LineB, 5));
        (await s.C.PostAsync($"/api/store-credit-notes/{scn.Id}/submit", null)).EnsureSuccessStatusCode();
        (await s.C.PostAsync($"/api/store-credit-notes/{scn.Id}/submit", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await s.C.DeleteAsync($"/api/store-credit-notes/{scn.Id}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var cancelled = (await (await s.C.PostAsync($"/api/store-credit-notes/{scn.Id}/cancel", null)).Content
            .ReadFromJsonAsync<StoreCreditNoteDto>())!;
        cancelled.Status.Should().Be("Cancelled");
        cancelled.CancelledAt.Should().NotBeNull();
        (await Stock(s, s.ProductA)).Should().Be(0);
        (await Stock(s, s.ProductB)).Should().Be(0);
        var ledger = (await s.C.GetFromJsonAsync<PagedResult<StockLedgerRow>>($"/api/stock/ledger?productId={s.ProductA}"))!.Items;
        ledger.Where(r => r.VoucherType == "Store Credit Note").Select(r => (r.IsReversal, r.QtyChange)).Should().BeEquivalentTo([(false, 10), (true, -10)]);
        (await s.C.GetFromJsonAsync<GoodsReceiptDto>($"/api/goods-receipts/{s.Grn.Id}"))!.Lines.Select(l => l.CreditedQty).Should().Equal(0, 0);
        (await s.C.PostAsync($"/api/store-credit-notes/{scn.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // The quantity can be credited again.
        await Draft(s, (s.LineA, 10));
    }

    [Fact]
    public async Task A_live_credit_note_blocks_grn_cancel_and_re_inspection()
    {
        var s = await SubmittedGrn();
        (await Inspect(s, Inspection(s, 10, 5))).EnsureSuccessStatusCode();
        var scn = await Draft(s, (s.LineA, 4));

        var reinspect = await Inspect(s, Inspection(s, 9, 5));
        reinspect.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await reinspect.Content.ReadAsStringAsync()).Should().Contain(scn.Number).And.Contain("delete it");
        (await s.C.PostAsync($"/api/goods-receipts/{s.Grn.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await s.C.PostAsync($"/api/store-credit-notes/{scn.Id}/submit", null)).EnsureSuccessStatusCode();
        var cancelGrn = await s.C.PostAsync($"/api/goods-receipts/{s.Grn.Id}/cancel", null);
        cancelGrn.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await cancelGrn.Content.ReadAsStringAsync()).Should().Contain("cancel it");

        (await s.C.PostAsync($"/api/store-credit-notes/{scn.Id}/cancel", null)).EnsureSuccessStatusCode();
        (await Inspect(s, Inspection(s, 9, 5))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await s.C.PostAsync($"/api/goods-receipts/{s.Grn.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        // A cancelled GRN can't be inspected or credited.
        (await Inspect(s, Inspection(s, 10, 5))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await s.C.PostAsJsonAsync("/api/store-credit-notes", Scn(s, (s.LineA, 1)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Drafts_are_edited_and_deleted_and_bad_requests_refused()
    {
        var s = await SubmittedGrn();
        (await Inspect(s, Inspection(s, 10, 5))).EnsureSuccessStatusCode();
        var scn = await Draft(s, (s.LineA, 4));
        var edited = await s.C.PutAsJsonAsync($"/api/store-credit-notes/{scn.Id}", Scn(s, (s.LineA, 5), (s.LineB, 1)) with { Remarks = " rack 4 " });
        edited.StatusCode.Should().Be(HttpStatusCode.OK, await edited.Content.ReadAsStringAsync());
        var e = (await edited.Content.ReadFromJsonAsync<StoreCreditNoteDto>())!;
        e.Lines.Select(l => l.Quantity).Should().Equal(5, 1);
        e.Remarks.Should().Be("rack 4");
        e.TotalValue.Should().Be(305m);

        (await s.C.PostAsJsonAsync("/api/store-credit-notes", Scn(s, (s.LineA, 1), (s.LineA, 1)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await s.C.PostAsJsonAsync("/api/store-credit-notes", Scn(s, (Guid.NewGuid(), 1)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await s.C.PostAsJsonAsync("/api/store-credit-notes", Scn(s, (s.LineA, 1)) with { ScnDate = Today.AddDays(1) }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await s.C.PostAsJsonAsync("/api/store-credit-notes", Scn(s, (s.LineA, 1)) with { StoreId = Guid.NewGuid() }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        var inactive = (await (await s.C.PostAsJsonAsync("/api/stores", new UpsertStoreRequest("OLD", "Old store", null, IsActive: false)))
            .Content.ReadFromJsonAsync<StoreDto>())!;
        (await s.C.PostAsJsonAsync("/api/store-credit-notes", Scn(s, (s.LineA, 1)) with { StoreId = inactive.Id }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await s.C.DeleteAsync($"/api/store-credit-notes/{scn.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await s.C.GetAsync($"/api/store-credit-notes/{scn.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Managers_inspect_and_credit_but_cannot_cancel_and_users_have_no_access()
    {
        var owner = await NewOrg();
        var s = await SubmittedGrn(owner);
        var manager = await NewUserIn(owner, "Manager");
        var user = await NewUserIn(owner, "User");
        var m = s with { C = manager };

        (await Inspect(m, Inspection(s, 10, 5))).StatusCode.Should().Be(HttpStatusCode.OK);
        var scn = await Draft(m, (s.LineA, 10));
        scn.CreatedBy.Should().Be("Manager");
        (await manager.PostAsync($"/api/store-credit-notes/{scn.Id}/submit", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await manager.PostAsync($"/api/store-credit-notes/{scn.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        // The credit note screen shows the GRN it came from.
        (await manager.GetAsync($"/api/goods-receipts/{s.Grn.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);

        (await user.GetAsync("/api/incoming-inspections")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await user.GetAsync("/api/store-credit-notes")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await user.PutAsJsonAsync($"/api/incoming-inspections/{s.Grn.Id}", Inspection(s, 10, 5))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Another_organization_cannot_see_inspect_or_credit()
    {
        var s = await SubmittedGrn();
        (await Inspect(s, Inspection(s, 10, 5))).EnsureSuccessStatusCode();
        var scn = await Draft(s, (s.LineA, 1));
        var other = await NewOrg();
        (await other.GetAsync($"/api/incoming-inspections/{s.Grn.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.PutAsJsonAsync($"/api/incoming-inspections/{s.Grn.Id}", Inspection(s, 10, 5))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.GetAsync($"/api/store-credit-notes/{scn.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.PostAsync($"/api/store-credit-notes/{scn.Id}/submit", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.GetFromJsonAsync<List<CreditableReceiptDto>>("/api/store-credit-notes/open-receipts"))!.Should().BeEmpty();
        (await other.PostAsJsonAsync("/api/store-credit-notes", Scn(s, (s.LineA, 1)))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
