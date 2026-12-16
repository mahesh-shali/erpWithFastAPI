using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using Erp.Api.Services;
using Erp.Api.Domain;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>Purchase Bills: vendors' tax invoices against accepted GRN quantities (ROADMAP.md Phase 1).</summary>
[Collection(ApiCollection.Name)]
public class PurchaseBillTests(ApiFactory factory)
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
    /// Vendor (30 days' terms) with a submitted GRN of 10 × A (PO 50 less 10 %, GST 18 %) and 5 × B (80, GST 18 %),
    /// inspected unless asked otherwise: 8 of A and all 5 of B accepted.
    /// </summary>
    private sealed record Setup(HttpClient C, Guid VendorId, GoodsReceiptDto Grn)
    {
        public Guid LineA => Grn.Lines[0].Id;
        public Guid LineB => Grn.Lines[1].Id;
    }

    private async Task<Setup> AcceptedGrn(HttpClient? owner = null, bool inspect = true, Guid? vendorId = null)
    {
        var c = owner ?? await NewOrg();
        var vendor = vendorId ?? (await (await c.PostAsJsonAsync("/api/vendors",
            new UpsertVendorRequest("Steel Mart", PaymentTermsDays: 30))).Content.ReadFromJsonAsync<VendorDto>())!.Id;
        async Task<Guid> Item(string sku)
        {
            var r = await c.PostAsJsonAsync("/api/products", new UpsertProductRequest(sku, "Item " + sku, null, 100, 0, TaxRate: 18));
            r.StatusCode.Should().Be(HttpStatusCode.Created);
            return (await r.Content.ReadFromJsonAsync<ProductDto>())!.Id;
        }
        var a = await Item("A-" + Guid.NewGuid().ToString("N")[..6]);
        var b = await Item("B-" + Guid.NewGuid().ToString("N")[..6]);
        var res = await c.PostAsJsonAsync("/api/purchase-orders", new UpsertPurchaseOrderRequest(vendor, "Purchase", null, null, null,
            null, null, null, 0, 0, 0, 0, [new PurchaseOrderLineRequest(a, 10, 50, 10), new PurchaseOrderLineRequest(b, 5, 80)]));
        res.StatusCode.Should().Be(HttpStatusCode.Created);
        var po = (await res.Content.ReadFromJsonAsync<PurchaseOrderDto>())!;
        (await c.PostAsync($"/api/approvals/purchase-order/{po.Id}/approve", null)).EnsureSuccessStatusCode();
        var g = await c.PostAsJsonAsync("/api/goods-receipts", new UpsertGoodsReceiptRequest(po.Id, null, "DC-1", Today, null, null,
            [new GoodsReceiptLineRequest(po.Lines[0].Id, 10), new GoodsReceiptLineRequest(po.Lines[1].Id, 5)]));
        g.StatusCode.Should().Be(HttpStatusCode.Created, await g.Content.ReadAsStringAsync());
        var grn = (await g.Content.ReadFromJsonAsync<GoodsReceiptDto>())!;
        (await c.PostAsync($"/api/goods-receipts/{grn.Id}/submit", null)).EnsureSuccessStatusCode();
        if (inspect)
            (await c.PutAsJsonAsync($"/api/incoming-inspections/{grn.Id}", new RecordInspectionRequest(null, [
                new InspectionLineRequest(grn.Lines[0].Id, 8, 2, "Dents"), new InspectionLineRequest(grn.Lines[1].Id, 5, 0)])))
                .EnsureSuccessStatusCode();
        grn = (await c.GetFromJsonAsync<GoodsReceiptDto>($"/api/goods-receipts/{grn.Id}"))!;
        return new Setup(c, vendor, grn);
    }

    private static UpsertPurchaseBillRequest Bill(Setup s, string invoiceNo, params (Guid Line, int Qty)[] lines) =>
        new(s.VendorId, null, invoiceNo, Today, null, null, 100, 0, 0, 0,
            lines.Select(l => new PurchaseBillLineRequest(l.Line, l.Qty, l.Line == s.LineA ? 50 : 80, l.Line == s.LineA ? 10 : 0, 18)).ToList());

    private static async Task<PurchaseBillDto> Draft(Setup s, UpsertPurchaseBillRequest req)
    {
        var res = await s.C.PostAsJsonAsync("/api/purchase-bills", req);
        res.StatusCode.Should().Be(HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<PurchaseBillDto>())!;
    }

    private static Task<HttpResponseMessage> Submit(Setup s, Guid id) => s.C.PostAsync($"/api/purchase-bills/{id}/submit", null);
    private static async Task<List<BillableLineDto>> Billable(Setup s) =>
        (await s.C.GetFromJsonAsync<List<BillableLineDto>>($"/api/purchase-bills/billable?vendorId={s.VendorId}"))!;

    [Fact]
    public async Task A_bill_books_the_vendor_invoice_against_accepted_quantities()
    {
        var s = await AcceptedGrn();
        var billable = await Billable(s);
        billable.Select(l => (l.GrnNumber, l.PendingQty, l.Rate, l.DiscountPercent, l.TaxRate))
            .Should().Equal((s.Grn.Number, 8, 50m, 10m, 18m), (s.Grn.Number, 5, 80m, 0m, 18m));

        var bill = await Draft(s, Bill(s, " inv-101 ", (s.LineA, 8), (s.LineB, 5)));
        bill.Number.Should().Be($"PB/001/{Fy}");
        bill.Status.Should().Be("Draft");
        bill.VendorInvoiceNo.Should().Be("INV-101");
        bill.DueDate.Should().Be(Today.AddDays(30)); // vendor's payment terms
        // 8 × 50 less 10 % = 360 + 5 × 80 = 400; freight 100; GST 18 % on 760 and on the freight = 136.80 + 18
        bill.SubTotal.Should().Be(760m);
        bill.DiscountTotal.Should().Be(40m);
        bill.TaxableTotal.Should().Be(860m);
        bill.ChargesTax.Should().Be(18m);
        bill.TaxTotal.Should().Be(154.8m);
        bill.GrandTotal.Should().Be(1015m);
        bill.RoundOff.Should().Be(0.2m);
        bill.Lines.Select(l => (l.PoNumber.StartsWith("PO/"), l.PoRate, l.Amount)).Should().Equal((true, 50m, 360m), (true, 80m, 400m));
        (await s.C.GetFromJsonAsync<GoodsReceiptDto>($"/api/goods-receipts/{s.Grn.Id}"))!.Lines.Select(l => l.BilledQty)
            .Should().Equal(0, 0); // a draft books nothing

        var submitted = (await (await Submit(s, bill.Id)).Content.ReadFromJsonAsync<PurchaseBillDto>())!;
        submitted.Status.Should().Be("Submitted");
        submitted.SubmittedAt.Should().NotBeNull();
        submitted.Lines.Select(l => (l.BilledQty, l.PendingQty)).Should().Equal((8, 0), (5, 0));
        (await Billable(s)).Should().BeEmpty();
        var grn = (await s.C.GetFromJsonAsync<GoodsReceiptDto>($"/api/goods-receipts/{s.Grn.Id}"))!;
        grn.Lines.Select(l => l.BilledQty).Should().Equal(8, 5);
        grn.Bills.Should().ContainSingle(b => b.Number == bill.Number && b.Status == "Submitted" && b.Detail == "INV-101" && b.Amount == 1015m);
        (await s.C.GetFromJsonAsync<PagedResult<PurchaseBillSummaryDto>>("/api/purchase-bills?search=inv-101"))!
            .Items.Should().ContainSingle(b => b.Id == bill.Id && b.GrandTotal == 1015m);
    }

    [Fact]
    public async Task More_than_is_accepted_is_refused_on_save_and_again_on_submit()
    {
        var s = await AcceptedGrn();
        (await s.C.PostAsJsonAsync("/api/purchase-bills", Bill(s, "INV-1", (s.LineA, 9)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var first = await Draft(s, Bill(s, "INV-1", (s.LineA, 6)));
        var second = await Draft(s, Bill(s, "INV-2", (s.LineA, 6)));
        (await Submit(s, first.Id)).StatusCode.Should().Be(HttpStatusCode.OK);
        var refused = await Submit(s, second.Id);
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("Only 2 more");
        (await Billable(s)).Select(l => l.PendingQty).Should().Equal(2, 5);
    }

    [Fact]
    public async Task A_vendor_invoice_is_booked_once_until_its_bill_is_cancelled()
    {
        var s = await AcceptedGrn();
        var bill = await Draft(s, Bill(s, "INV-7", (s.LineA, 2)));
        (await s.C.PostAsJsonAsync("/api/purchase-bills", Bill(s, "inv-7", (s.LineB, 1)))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        // Editing the bill itself keeps its number.
        (await s.C.PutAsJsonAsync($"/api/purchase-bills/{bill.Id}", Bill(s, "INV-7", (s.LineA, 3)))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Submit(s, bill.Id)).EnsureSuccessStatusCode();

        var cancelled = (await (await s.C.PostAsync($"/api/purchase-bills/{bill.Id}/cancel", null)).Content.ReadFromJsonAsync<PurchaseBillDto>())!;
        cancelled.Status.Should().Be("Cancelled");
        cancelled.CancelledAt.Should().NotBeNull();
        (await s.C.GetFromJsonAsync<GoodsReceiptDto>($"/api/goods-receipts/{s.Grn.Id}"))!.Lines[0].BilledQty.Should().Be(0);
        (await s.C.PostAsync($"/api/purchase-bills/{bill.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await Draft(s, Bill(s, "INV-7", (s.LineA, 8)));
    }

    [Fact]
    public async Task A_live_bill_blocks_grn_cancel_and_re_inspection()
    {
        var s = await AcceptedGrn();
        var bill = await Draft(s, Bill(s, "INV-9", (s.LineB, 5)));
        var reinspect = await s.C.PutAsJsonAsync($"/api/incoming-inspections/{s.Grn.Id}", new RecordInspectionRequest(null,
            [new InspectionLineRequest(s.LineA, 10, 0), new InspectionLineRequest(s.LineB, 5, 0)]));
        reinspect.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await reinspect.Content.ReadAsStringAsync()).Should().Contain(bill.Number).And.Contain("delete it");
        (await Submit(s, bill.Id)).EnsureSuccessStatusCode();
        var cancelGrn = await s.C.PostAsync($"/api/goods-receipts/{s.Grn.Id}/cancel", null);
        cancelGrn.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await cancelGrn.Content.ReadAsStringAsync()).Should().Contain("cancel it");

        (await s.C.PostAsync($"/api/purchase-bills/{bill.Id}/cancel", null)).EnsureSuccessStatusCode();
        (await s.C.PostAsync($"/api/goods-receipts/{s.Grn.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Billable(s)).Should().BeEmpty();
    }

    [Fact]
    public async Task Invalid_bills_are_refused()
    {
        var s = await AcceptedGrn();
        async Task Refused(UpsertPurchaseBillRequest req, HttpStatusCode code, string because) =>
            (await s.C.PostAsJsonAsync("/api/purchase-bills", req)).StatusCode.Should().Be(code, because);

        await Refused(Bill(s, "X1", (s.LineA, 1), (s.LineA, 1)), HttpStatusCode.BadRequest, "a line twice");
        await Refused(Bill(s, "X1", (Guid.NewGuid(), 1)), HttpStatusCode.BadRequest, "an unknown line");
        await Refused(Bill(s, "X1", (s.LineA, 1)) with { BillDate = Today.AddDays(1) }, HttpStatusCode.BadRequest, "future bill date");
        await Refused(Bill(s, "X1", (s.LineA, 1)) with { VendorInvoiceDate = Today.AddDays(1) }, HttpStatusCode.BadRequest, "invoice after the bill");
        await Refused(Bill(s, "X1", (s.LineA, 1)) with { DueDate = Today.AddDays(-1) }, HttpStatusCode.BadRequest, "due before the invoice");
        await Refused(Bill(s, "X1", (s.LineA, 1)) with { VendorId = Guid.NewGuid() }, HttpStatusCode.NotFound, "unknown vendor");

        // Another vendor's GRN line can't go on this vendor's bill.
        var other = (await (await s.C.PostAsJsonAsync("/api/vendors", new UpsertVendorRequest("Other Metals"))).Content.ReadFromJsonAsync<VendorDto>())!;
        await Refused(Bill(s, "X1", (s.LineA, 1)) with { VendorId = other.Id }, HttpStatusCode.BadRequest, "GRN of another vendor");

        // A GRN that isn't inspected has nothing to bill.
        var notInspected = await AcceptedGrn(s.C, inspect: false, vendorId: s.VendorId);
        (await Billable(s)).Should().NotContain(l => l.GoodsReceiptId == notInspected.Grn.Id);
        await Refused(Bill(s, "X1", (notInspected.LineA, 1)), HttpStatusCode.BadRequest, "not inspected");
    }

    [Fact]
    public async Task Drafts_are_edited_and_deleted()
    {
        var s = await AcceptedGrn();
        var bill = await Draft(s, Bill(s, "INV-3", (s.LineA, 2)));
        var res = await s.C.PutAsJsonAsync($"/api/purchase-bills/{bill.Id}",
            Bill(s, "INV-3", (s.LineB, 5)) with { Remarks = " short shipment ", DueDate = Today.AddDays(45), Freight = 0 });
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        var e = (await res.Content.ReadFromJsonAsync<PurchaseBillDto>())!;
        e.Lines.Should().ContainSingle(l => l.Quantity == 5 && l.Amount == 400m);
        e.Remarks.Should().Be("short shipment");
        e.DueDate.Should().Be(Today.AddDays(45));
        e.GrandTotal.Should().Be(472m);
        (await s.C.DeleteAsync($"/api/purchase-bills/{bill.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await s.C.GetAsync($"/api/purchase-bills/{bill.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var submitted = await Draft(s, Bill(s, "INV-4", (s.LineA, 1)));
        (await Submit(s, submitted.Id)).EnsureSuccessStatusCode();
        (await s.C.PutAsJsonAsync($"/api/purchase-bills/{submitted.Id}", Bill(s, "INV-4", (s.LineA, 2)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await s.C.DeleteAsync($"/api/purchase-bills/{submitted.Id}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Managers_book_and_submit_but_cannot_cancel_and_users_have_no_access()
    {
        var owner = await NewOrg();
        var s = await AcceptedGrn(owner);
        var manager = await NewUserIn(owner, "Manager");
        var user = await NewUserIn(owner, "User");
        var m = s with { C = manager };

        (await manager.GetFromJsonAsync<List<VendorDto>>("/api/purchase/lookups/vendors"))!.Should().ContainSingle(v => v.Id == s.VendorId);
        var bill = await Draft(m, Bill(s, "INV-5", (s.LineA, 8)));
        bill.CreatedBy.Should().Be("Manager");
        (await Submit(m, bill.Id)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await manager.PostAsync($"/api/purchase-bills/{bill.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await user.GetAsync("/api/purchase-bills")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await user.GetAsync($"/api/purchase-bills/billable?vendorId={s.VendorId}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await user.PostAsJsonAsync("/api/purchase-bills", Bill(s, "INV-6", (s.LineB, 1)))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Another_organization_cannot_see_or_bill()
    {
        var s = await AcceptedGrn();
        var bill = await Draft(s, Bill(s, "INV-8", (s.LineA, 1)));
        var other = await NewOrg();
        (await other.GetAsync($"/api/purchase-bills/{bill.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.PostAsync($"/api/purchase-bills/{bill.Id}/submit", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.GetFromJsonAsync<List<BillableLineDto>>($"/api/purchase-bills/billable?vendorId={s.VendorId}"))!.Should().BeEmpty();
        (await other.PostAsJsonAsync("/api/purchase-bills", Bill(s, "INV-8", (s.LineA, 1)))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
