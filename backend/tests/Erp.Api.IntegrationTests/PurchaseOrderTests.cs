using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using Erp.Api.Services;
using Erp.Api.Domain;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>Purchase Orders and Planning › Authorisation (ROADMAP.md Phase 1).</summary>
[Collection(ApiCollection.Name)]
public class PurchaseOrderTests(ApiFactory factory)
{
    private const string Pw = "Passw0rd!";
    private static string Fy => FinancialYear.Label(TimeProvider.System.BusinessDate());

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

    private sealed record Setup(HttpClient C, Guid Vendor, Guid ItemA, Guid ItemB);

    /// <summary>An org with a vendor in Karnataka and two items: A (GST 18 %) and B (GST 5 %).</summary>
    private async Task<Setup> Arrange(HttpClient? owner = null)
    {
        var c = owner ?? await NewOrg();
        var v = await c.PostAsJsonAsync("/api/vendors", new UpsertVendorRequest("Steel Mart", State: "Karnataka"));
        v.StatusCode.Should().Be(HttpStatusCode.Created);
        async Task<Guid> Item(string sku, decimal gst)
        {
            var r = await c.PostAsJsonAsync("/api/products", new UpsertProductRequest(sku, "Item " + sku, null, 100, 0, TaxRate: gst));
            r.StatusCode.Should().Be(HttpStatusCode.Created);
            return (await r.Content.ReadFromJsonAsync<ProductDto>())!.Id;
        }
        return new Setup(c, (await v.Content.ReadFromJsonAsync<VendorDto>())!.Id,
            await Item("A-" + Guid.NewGuid().ToString("N")[..6], 18), await Item("B-" + Guid.NewGuid().ToString("N")[..6], 5));
    }

    private static UpsertPurchaseOrderRequest Order(Setup s, string type = "Purchase", decimal freight = 100, decimal pf = 50,
        decimal other = 10.3m, DateOnly? poDate = null, DateOnly? delivery = null, List<PurchaseOrderLineRequest>? lines = null) =>
        new(s.Vendor, type, poDate, delivery, "VQ-17", "30 days", "Ex-works", null, freight, pf, 0, other,
            lines ??
            [
                new PurchaseOrderLineRequest(s.ItemA, 10, 100, DiscountPercent: 10),
                new PurchaseOrderLineRequest(s.ItemB, 5, 200),
            ]);

    private static async Task<PurchaseOrderDto> Create(Setup s, UpsertPurchaseOrderRequest? req = null)
    {
        var res = await s.C.PostAsJsonAsync("/api/purchase-orders", req ?? Order(s));
        res.StatusCode.Should().Be(HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<PurchaseOrderDto>())!;
    }

    [Fact]
    public async Task Order_is_numbered_per_financial_year_and_totals_include_charges_and_their_gst()
    {
        var s = await Arrange();
        var po = await Create(s);

        po.Number.Should().Be($"PO/001/{Fy}");
        po.Status.Should().Be("Pending");
        po.ApprovalStatus.Should().Be("Pending");
        po.CreatedBy.Should().Be("Owner");
        // A: 10 × 100 = 1000, −10 % = 900, GST 18 % = 162 · B: 5 × 200 = 1000, item's GST 5 % = 50
        po.Lines.Select(l => (l.Amount, l.TaxAmount, l.TaxRate)).Should().Equal((900m, 162m, 18m), (1000m, 50m, 5m));
        po.GrossTotal.Should().Be(2000);
        po.DiscountTotal.Should().Be(100);
        po.SubTotal.Should().Be(1900);
        po.TaxableTotal.Should().Be(2050);       // + freight 100 + P&F 50
        po.ChargesTax.Should().Be(27);           // 150 at the highest line rate, 18 %
        po.TaxTotal.Should().Be(239);
        po.GrandTotal.Should().Be(2299);         // 2050 + 239 + other 10.30 = 2299.30
        po.RoundOff.Should().Be(-0.30m);
        po.AmountInWords.Should().Be("Rupees Two Thousand Two Hundred Ninety Nine Only");
        po.IsInterState.Should().BeFalse();      // company state not set yet

        (await Create(s)).Number.Should().Be($"PO/002/{Fy}");

        (await s.C.PutAsJsonAsync("/api/company", new UpdateCompanyRequest("Owner Co", null, "Maharashtra", null, null, null)))
            .EnsureSuccessStatusCode();
        (await s.C.GetFromJsonAsync<PurchaseOrderDto>($"/api/purchase-orders/{po.Id}"))!.IsInterState.Should().BeTrue();
    }

    [Fact]
    public async Task A_foreign_vendor_with_an_indian_looking_state_code_is_inter_state()
    {
        var s = await Arrange();
        (await s.C.PutAsJsonAsync("/api/company", new UpdateCompanyRequest("Owner Co", null, "Tamil Nadu", null, null, null)))
            .EnsureSuccessStatusCode();
        async Task<bool> InterState(string state, string country)
        {
            var v = await s.C.PostAsJsonAsync("/api/vendors", new UpsertVendorRequest("Vendor " + Guid.NewGuid().ToString("N")[..6], State: state, Country: country));
            v.StatusCode.Should().Be(HttpStatusCode.Created);
            var vendor = (await v.Content.ReadFromJsonAsync<VendorDto>())!.Id;
            return (await Create(s, Order(s with { Vendor = vendor }))).IsInterState;
        }
        (await InterState("TN", "USA")).Should().BeTrue();     // Tennessee: IGST, not CGST + SGST
        (await InterState("TN", "India")).Should().BeFalse();  // Tamil Nadu
    }

    [Fact]
    public async Task Authorising_locks_the_order_and_takes_it_off_the_pending_list()
    {
        var s = await Arrange();
        var po = await Create(s);

        var pending = (await s.C.GetFromJsonAsync<List<PendingApprovalDto>>("/api/approvals/pending?type=purchase-order"))!;
        pending.Should().ContainSingle().Which.Should().Match<PendingApprovalDto>(p =>
            p.Id == po.Id && p.Party == "Steel Mart" && p.Amount == 2299 && p.Route == $"/purchase/orders/{po.Id}");
        (await s.C.GetFromJsonAsync<List<ApprovalTypeDto>>("/api/approvals/types"))!
            .Should().ContainSingle(t => t.Type == "purchase-order" && t.Pending == 1);

        var ok = await s.C.PostAsync($"/api/approvals/purchase-order/{po.Id}/approve", null);
        ok.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ok.Content.ReadFromJsonAsync<ApprovalResultDto>())!.ApprovalStatus.Should().Be("Authorized");

        var authorized = (await s.C.GetFromJsonAsync<PurchaseOrderDto>($"/api/purchase-orders/{po.Id}"))!;
        authorized.ApprovalStatus.Should().Be("Authorized");
        authorized.ApprovedBy.Should().Be("Owner");
        authorized.ApprovedAt.Should().NotBeNull();
        (await s.C.GetFromJsonAsync<List<PendingApprovalDto>>("/api/approvals/pending"))!.Should().BeEmpty();

        (await s.C.PutAsJsonAsync($"/api/purchase-orders/{po.Id}", Order(s))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await s.C.DeleteAsync($"/api/purchase-orders/{po.Id}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await s.C.PostAsync($"/api/approvals/purchase-order/{po.Id}/approve", null)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await s.C.PostAsJsonAsync($"/api/approvals/purchase-order/{po.Id}/reject", new RejectRequest("Too late")))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        var cancel = await s.C.PostAsync($"/api/purchase-orders/{po.Id}/cancel", null);
        cancel.StatusCode.Should().Be(HttpStatusCode.OK);
        (await cancel.Content.ReadFromJsonAsync<PurchaseOrderDto>())!.Status.Should().Be("Cancelled");
        (await s.C.PostAsync($"/api/purchase-orders/{po.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_rejected_order_is_edited_and_goes_back_for_approval()
    {
        var s = await Arrange();
        var po = await Create(s);

        (await s.C.PostAsJsonAsync($"/api/approvals/purchase-order/{po.Id}/reject", new RejectRequest("no")))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest); // reason too short
        (await s.C.PostAsJsonAsync($"/api/approvals/purchase-order/{po.Id}/reject", new RejectRequest("Rate too high")))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var rejected = (await s.C.GetFromJsonAsync<PurchaseOrderDto>($"/api/purchase-orders/{po.Id}"))!;
        rejected.ApprovalStatus.Should().Be("Rejected");
        rejected.ApprovalRemarks.Should().Be("Rate too high");
        (await s.C.PostAsync($"/api/purchase-orders/{po.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var put = await s.C.PutAsJsonAsync($"/api/purchase-orders/{po.Id}",
            Order(s, lines: [new PurchaseOrderLineRequest(s.ItemA, 10, 90)]));
        put.StatusCode.Should().Be(HttpStatusCode.OK);
        var resubmitted = (await put.Content.ReadFromJsonAsync<PurchaseOrderDto>())!;
        resubmitted.ApprovalStatus.Should().Be("Pending");
        resubmitted.Number.Should().Be(po.Number);
        resubmitted.Lines.Should().ContainSingle().Which.Rate.Should().Be(90);
        (await s.C.GetFromJsonAsync<List<PendingApprovalDto>>("/api/approvals/pending"))!.Should().ContainSingle(p => p.Id == po.Id);

        (await s.C.DeleteAsync($"/api/purchase-orders/{po.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await s.C.GetAsync($"/api/purchase-orders/{po.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task List_filters_by_status_approval_and_search()
    {
        var s = await Arrange();
        var a = await Create(s);
        await Create(s, Order(s, type: "Subcontract"));
        (await s.C.PostAsync($"/api/approvals/purchase-order/{a.Id}/approve", null)).EnsureSuccessStatusCode();

        var all = (await s.C.GetFromJsonAsync<PagedResult<PurchaseOrderSummaryDto>>("/api/purchase-orders"))!;
        all.Total.Should().Be(2);
        all.Items[0].PoType.Should().Be("Subcontract"); // newest first
        all.Items[1].Should().Match<PurchaseOrderSummaryDto>(p => p.OrderedQty == 15 && p.ReceivedQty == 0 && p.LineCount == 2);
        (await s.C.GetFromJsonAsync<PagedResult<PurchaseOrderSummaryDto>>("/api/purchase-orders?approval=Authorized"))!
            .Items.Should().ContainSingle().Which.Id.Should().Be(a.Id);
        (await s.C.GetFromJsonAsync<PagedResult<PurchaseOrderSummaryDto>>("/api/purchase-orders?search=steel"))!.Total.Should().Be(2);
        (await s.C.GetFromJsonAsync<PagedResult<PurchaseOrderSummaryDto>>("/api/purchase-orders?search=VQ-17&status=Cancelled"))!
            .Total.Should().Be(0);
    }

    [Fact]
    public async Task Invalid_orders_are_refused()
    {
        var s = await Arrange();
        var today = TimeProvider.System.BusinessDate();
        async Task Expect(UpsertPurchaseOrderRequest req, HttpStatusCode code) =>
            (await s.C.PostAsJsonAsync("/api/purchase-orders", req)).StatusCode.Should().Be(code);

        await Expect(Order(s) with { VendorId = Guid.NewGuid() }, HttpStatusCode.NotFound);
        await Expect(Order(s, type: "Barter"), HttpStatusCode.BadRequest);
        await Expect(Order(s, lines: []), HttpStatusCode.BadRequest);
        await Expect(Order(s, lines: [new(s.ItemA, 1, 10), new(s.ItemA, 2, 10)]), HttpStatusCode.BadRequest);
        await Expect(Order(s, lines: [new(Guid.NewGuid(), 1, 10)]), HttpStatusCode.NotFound);
        await Expect(Order(s, poDate: today.AddDays(1)), HttpStatusCode.BadRequest);
        await Expect(Order(s, delivery: today.AddDays(-1)), HttpStatusCode.BadRequest);
        await Expect(Order(s, lines: [new(s.ItemA, 1, 10, DueDate: today.AddDays(-1))]), HttpStatusCode.BadRequest);
        await Expect(Order(s, lines: [new(s.ItemA, 0, 10)]), HttpStatusCode.BadRequest);
        await Expect(Order(s, lines: [new(s.ItemA, 1, 10, DiscountPercent: 101)]), HttpStatusCode.BadRequest);
        await Expect(Order(s, freight: -1), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Managers_raise_orders_and_see_approvals_but_only_admins_authorise()
    {
        var owner = await NewOrg();
        var s = await Arrange(owner);
        var manager = await NewUserIn(owner, "Manager");
        var admin = await NewUserIn(owner, "Admin");
        var user = await NewUserIn(owner, "User");

        var po = await Create(s with { C = manager });
        (await manager.GetAsync("/api/approvals/pending")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await manager.PostAsync($"/api/approvals/purchase-order/{po.Id}/approve", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await manager.DeleteAsync($"/api/purchase-orders/{po.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await user.GetAsync("/api/purchase-orders")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await user.GetAsync("/api/approvals/pending")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await admin.PostAsync($"/api/approvals/purchase-order/{po.Id}/approve", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await admin.GetFromJsonAsync<PurchaseOrderDto>($"/api/purchase-orders/{po.Id}"))!.ApprovedBy.Should().Be("Admin");
    }

    [Fact]
    public async Task Another_organization_cannot_see_or_approve_an_order()
    {
        var s = await Arrange();
        var po = await Create(s);
        var other = await NewOrg();

        (await other.GetAsync($"/api/purchase-orders/{po.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.PostAsync($"/api/approvals/purchase-order/{po.Id}/approve", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.DeleteAsync($"/api/purchase-orders/{po.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.GetFromJsonAsync<List<PendingApprovalDto>>("/api/approvals/pending"))!.Should().BeEmpty();
        (await other.GetFromJsonAsync<PagedResult<PurchaseOrderSummaryDto>>("/api/purchase-orders"))!.Total.Should().Be(0);
        // A new organization's numbering starts at 001 too.
        (await Create(await Arrange(other))).Number.Should().Be($"PO/001/{Fy}");
    }

    [Fact]
    public async Task A_vendor_with_orders_cannot_be_deleted()
    {
        var s = await Arrange();
        await Create(s);
        var res = await s.C.DeleteAsync($"/api/vendors/{s.Vendor}");
        res.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await res.Content.ReadAsStringAsync()).Should().Contain("purchase orders");
    }

    [Fact]
    public async Task Unknown_approval_type_is_not_found()
    {
        var c = await NewOrg();
        (await c.PostAsync($"/api/approvals/leave/{Guid.NewGuid()}/approve", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Vendor_lookup_leaves_out_bank_details()
    {
        var c = await NewOrg();
        (await c.PostAsJsonAsync("/api/vendors", new UpsertVendorRequest("Bank Vendor", BankAccountNo: "50100123456789")))
            .EnsureSuccessStatusCode();
        var v = (await c.GetFromJsonAsync<List<VendorDto>>("/api/purchase/lookups/vendors"))!.Single();
        v.Name.Should().Be("Bank Vendor");
        v.BankAccountNo.Should().BeNull();
    }
}

public class FinancialYearTests
{
    [Theory]
    [InlineData("2026-04-01", 2026, "2026-27")]
    [InlineData("2027-03-31", 2026, "2026-27")]
    [InlineData("2026-03-31", 2025, "2025-26")]
    [InlineData("2099-12-31", 2099, "2099-00")]
    public void Label_runs_april_to_march(string date, int start, string label)
    {
        var d = DateOnly.Parse(date);
        FinancialYear.StartYear(d).Should().Be(start);
        FinancialYear.Label(d).Should().Be(label);
    }
}
