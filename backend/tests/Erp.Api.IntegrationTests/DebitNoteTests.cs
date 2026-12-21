using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using Erp.Api.Services;
using Erp.Api.Domain;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>Debit Notes: rejected material returned to the vendor, and rate differences on purchase bills (ROADMAP.md Phase 1).</summary>
[Collection(ApiCollection.Name)]
public class DebitNoteTests(ApiFactory factory)
{
    private const string Pw = "Passw0rd!";
    private const string Rejection = "Rejection";
    private const string RateDifference = "Rate Difference";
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
    /// A submitted, inspected GRN: 10 × A received (PO 50 less 10 %, GST 18 %), 8 accepted and 2 rejected ("Dents"); 5 × B
    /// (80) all accepted. With <paramref name="billed"/> a submitted bill for the 8 × A at the PO rate (amount 360).
    /// </summary>
    private sealed record Setup(HttpClient C, Guid VendorId, GoodsReceiptDto Grn, PurchaseBillDto? Bill)
    {
        public Guid LineA => Grn.Lines[0].Id;
        public Guid BillLineA => Bill!.Lines[0].Id;
    }

    private async Task<Setup> Inspected(HttpClient? owner = null, bool billed = false)
    {
        var c = owner ?? await NewOrg();
        var vendor = (await (await c.PostAsJsonAsync("/api/vendors", new UpsertVendorRequest("Steel Mart"))).Content.ReadFromJsonAsync<VendorDto>())!.Id;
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
        (await c.PutAsJsonAsync($"/api/incoming-inspections/{grn.Id}", new RecordInspectionRequest(null, [
            new InspectionLineRequest(grn.Lines[0].Id, 8, 2, "Dents"), new InspectionLineRequest(grn.Lines[1].Id, 5, 0)])))
            .EnsureSuccessStatusCode();
        grn = (await c.GetFromJsonAsync<GoodsReceiptDto>($"/api/goods-receipts/{grn.Id}"))!;
        PurchaseBillDto? bill = null;
        if (billed)
        {
            var br = await c.PostAsJsonAsync("/api/purchase-bills", new UpsertPurchaseBillRequest(vendor, null, "INV-" + Guid.NewGuid().ToString("N")[..6],
                Today, null, null, 0, 0, 0, 0, [new PurchaseBillLineRequest(grn.Lines[0].Id, 8, 50, 10, 18)]));
            br.StatusCode.Should().Be(HttpStatusCode.Created, await br.Content.ReadAsStringAsync());
            bill = (await br.Content.ReadFromJsonAsync<PurchaseBillDto>())!;
            (await c.PostAsync($"/api/purchase-bills/{bill.Id}/submit", null)).EnsureSuccessStatusCode();
        }
        return new Setup(c, vendor, grn, bill);
    }

    private static UpsertDebitNoteRequest Note(Setup s, string kind, params (Guid Line, int Qty, decimal Rate)[] lines) =>
        new(s.VendorId, kind, null, kind == Rejection ? "Rejected at inspection" : "Billed above the agreed rate", null,
            lines.Select(l => new DebitNoteLineRequest(l.Line, l.Qty, l.Rate)).ToList());

    private static async Task<DebitNoteDto> Draft(Setup s, UpsertDebitNoteRequest req)
    {
        var res = await s.C.PostAsJsonAsync("/api/debit-notes", req);
        res.StatusCode.Should().Be(HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<DebitNoteDto>())!;
    }

    private static Task<HttpResponseMessage> Submit(Setup s, Guid id) => s.C.PostAsync($"/api/debit-notes/{id}/submit", null);
    private static Task<HttpResponseMessage> Cancel(Setup s, Guid id) => s.C.PostAsync($"/api/debit-notes/{id}/cancel", null);
    private static async Task<List<DebitableLineDto>> Debitable(Setup s, string kind) =>
        (await s.C.GetFromJsonAsync<List<DebitableLineDto>>($"/api/debit-notes/debitable?vendorId={s.VendorId}&kind={Uri.EscapeDataString(kind)}"))!;

    [Fact]
    public async Task A_rejection_note_returns_rejected_quantity_at_the_po_rate()
    {
        var s = await Inspected();
        (await Debitable(s, Rejection)).Should().ContainSingle().Which.Should().Match<DebitableLineDto>(l =>
            l.SourceLineId == s.LineA && l.Available == 2 && l.Rate == 50m && l.DiscountPercent == 10m && l.TaxRate == 18m
            && l.Detail == "Dents" && l.SourceNumber == s.Grn.Number);
        (await s.C.PostAsJsonAsync("/api/debit-notes", Note(s, Rejection, (s.LineA, 3, 50)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var note = await Draft(s, Note(s, Rejection, (s.LineA, 2, 50)));
        note.Number.Should().Be($"DN/001/{Fy}");
        note.Kind.Should().Be(Rejection);
        note.Status.Should().Be("Draft");
        // 2 × 50 less 10 % = 90, GST 16.20 → 106.20 → 106
        (note.SubTotal, note.TaxTotal, note.GrandTotal, note.RoundOff).Should().Be((90m, 16.2m, 106m, -0.2m));
        note.Lines.Single().SourceNumber.Should().Be(s.Grn.Number);
        note.AmountInWords.Should().Contain("One Hundred Six");

        (await Submit(s, note.Id)).StatusCode.Should().Be(HttpStatusCode.OK);
        var grn = (await s.C.GetFromJsonAsync<GoodsReceiptDto>($"/api/goods-receipts/{s.Grn.Id}"))!;
        grn.Lines.Select(l => l.ReturnedQty).Should().Equal(2, 0);
        grn.DebitNotes.Should().ContainSingle(d => d.Number == note.Number && d.Status == "Submitted" && d.Amount == 106m);
        (await Debitable(s, Rejection)).Should().BeEmpty();
        (await s.C.GetFromJsonAsync<PagedResult<DebitNoteSummaryDto>>("/api/debit-notes?kind=Rejection"))!
            .Items.Should().ContainSingle(d => d.Id == note.Id && d.GrandTotal == 106m);

        // Cancel frees the quantity again.
        (await Cancel(s, note.Id)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Debitable(s, Rejection)).Single().Available.Should().Be(2);
    }

    [Fact]
    public async Task A_rate_difference_note_debits_part_of_a_bill_and_never_more_than_billed()
    {
        var s = await Inspected(billed: true);
        (await Debitable(s, RateDifference)).Should().ContainSingle(l => l.SourceLineId == s.BillLineA && l.Available == 8
            && l.Rate == 50m && l.AmountLeft == 360m && l.SourceNumber == s.Bill!.Number);

        // 8 × 5 = 40 (no discount on a difference), GST 7.20 → 47.20 → 47
        var note = await Draft(s, Note(s, RateDifference, (s.BillLineA, 8, 5)));
        (note.SubTotal, note.TaxTotal, note.GrandTotal).Should().Be((40m, 7.2m, 47m));
        (await Submit(s, note.Id)).EnsureSuccessStatusCode();
        var bill = (await s.C.GetFromJsonAsync<PurchaseBillDto>($"/api/purchase-bills/{s.Bill!.Id}"))!;
        bill.Lines.Single().DebitedAmount.Should().Be(40m);
        bill.DebitNotes.Should().ContainSingle(d => d.Number == note.Number && d.Detail == "Billed above the agreed rate");
        (await Debitable(s, RateDifference)).Single().AmountLeft.Should().Be(320m);

        (await s.C.PostAsJsonAsync("/api/debit-notes", Note(s, RateDifference, (s.BillLineA, 8, 51)))).StatusCode
            .Should().Be(HttpStatusCode.BadRequest, "the difference can't exceed the billed rate");
        (await s.C.PostAsJsonAsync("/api/debit-notes", Note(s, RateDifference, (s.BillLineA, 9, 1)))).StatusCode
            .Should().Be(HttpStatusCode.BadRequest, "only 8 were billed");
        var first = await Draft(s, Note(s, RateDifference, (s.BillLineA, 8, 25)));  // 200
        var second = await Draft(s, Note(s, RateDifference, (s.BillLineA, 8, 25))); // 200: together over the 320 left
        (await Submit(s, first.Id)).EnsureSuccessStatusCode();
        var refused = await Submit(s, second.Id);
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("Only 120.00 more");
    }

    [Fact]
    public async Task A_rate_difference_cant_take_off_money_already_paid_until_the_payment_keeps_it_as_an_advance()
    {
        var s = await Inspected(billed: true);
        var c = s.C;
        var checkout = await c.PostAsJsonAsync("/api/billing/checkout", new CheckoutRequest(PlanCode.ProMax, null));
        var plan = (await checkout.Content.ReadFromJsonAsync<PlanPaymentDto>())!;
        (await c.PostAsync($"/api/billing/payments/{plan.Id}/sync", null)).EnsureSuccessStatusCode();
        var account = (await (await c.PostAsJsonAsync("/api/bank-accounts", new UpsertBankAccountRequest("Main", "Bank", "HDFC", "50200011112222",
            "hdfc0001234", 10000m, Today.AddDays(-30)))).Content.ReadFromJsonAsync<BankAccountDto>())!.Id;
        var total = s.Bill!.GrandTotal;                                       // 8 × 50 − 10 % = 360 + 18 % = 425 (rounded)
        var paid = await c.PostAsJsonAsync("/api/payments", new RecordMoneyRequest(account, null, s.VendorId, null, null, "NEFT", "P1", total, null,
            [new(SettlementKind.PurchaseBill, s.Bill.Id, total, 0)]));
        paid.StatusCode.Should().Be(HttpStatusCode.Created, await paid.Content.ReadAsStringAsync());
        var payment = (await paid.Content.ReadFromJsonAsync<MoneyDto>())!;
        async Task<SettlementDto> Settlement() =>
            (await c.GetFromJsonAsync<SettlementDto>($"/api/payments/settlement/{SettlementKind.PurchaseBill}/{s.Bill.Id}"))!;

        // Fully paid: debiting 47 (8 × 5 + 18 %) would leave the bill owing −47 and the money nowhere.
        var note = await Draft(s, Note(s, RateDifference, (s.BillLineA, 8, 5)));
        var refused = await Submit(s, note.Id);
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await refused.Content.ReadAsStringAsync()).Should().Contain($"Take at least {note.GrandTotal:0.00} off");
        (await Settlement()).Outstanding.Should().Be(0);

        // The payment keeps 47 back as an advance; then the note goes through and the bill owes exactly nothing.
        (await c.PutAsJsonAsync($"/api/payments/{payment.Id}/allocations",
            new AllocateRequest([new(SettlementKind.PurchaseBill, s.Bill.Id, total - note.GrandTotal, 0)]))).EnsureSuccessStatusCode();
        (await Submit(s, note.Id)).EnsureSuccessStatusCode();
        (await Settlement()).Should().BeEquivalentTo(new { Total = total, Noted = note.GrandTotal, Settled = total - note.GrandTotal, Outstanding = 0m });
    }

    [Fact]
    public async Task In_the_general_ledger_only_a_rate_difference_lowers_what_the_vendor_gets()
    {
        var s = await Inspected(billed: true);
        (await Submit(s, (await Draft(s, Note(s, Rejection, (s.LineA, 2, 50)))).Id)).EnsureSuccessStatusCode();
        async Task<decimal> Vendor() => (await s.C.GetFromJsonAsync<TrialBalanceDto>($"/api/ledger?from={Today:yyyy-MM-dd}&to={Today:yyyy-MM-dd}"))!
            .Rows.Single(r => r.Key == $"vendor:{s.VendorId}").Closing;
        (await Vendor()).Should().Be(-s.Bill!.GrandTotal, "the bill never had the rejected goods on it");
        (await Submit(s, (await Draft(s, Note(s, RateDifference, (s.BillLineA, 8, 5)))).Id)).EnsureSuccessStatusCode();
        (await Vendor()).Should().Be(-s.Bill.GrandTotal + 47);
    }

    [Fact]
    public async Task Live_notes_lock_their_grn_and_bill()
    {
        var s = await Inspected(billed: true);
        var rejection = await Draft(s, Note(s, Rejection, (s.LineA, 1, 50)));
        var reinspect = await s.C.PutAsJsonAsync($"/api/incoming-inspections/{s.Grn.Id}", new RecordInspectionRequest(null,
            [new InspectionLineRequest(s.Grn.Lines[0].Id, 10, 0), new InspectionLineRequest(s.Grn.Lines[1].Id, 5, 0)]));
        reinspect.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await reinspect.Content.ReadAsStringAsync()).Should().Contain(rejection.Number);
        var rateNote = await Draft(s, Note(s, RateDifference, (s.BillLineA, 1, 1)));
        var cancelBill = await s.C.PostAsync($"/api/purchase-bills/{s.Bill!.Id}/cancel", null);
        cancelBill.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await cancelBill.Content.ReadAsStringAsync()).Should().Contain(rateNote.Number).And.Contain("delete it");

        (await s.C.DeleteAsync($"/api/debit-notes/{rateNote.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await s.C.PostAsync($"/api/purchase-bills/{s.Bill.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await Submit(s, rejection.Id)).EnsureSuccessStatusCode();
        var cancelGrn = await s.C.PostAsync($"/api/goods-receipts/{s.Grn.Id}/cancel", null);
        cancelGrn.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await cancelGrn.Content.ReadAsStringAsync()).Should().Contain(rejection.Number).And.Contain("cancel it");
        (await Cancel(s, rejection.Id)).EnsureSuccessStatusCode();
        (await s.C.PostAsync($"/api/goods-receipts/{s.Grn.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Invalid_notes_are_refused()
    {
        var s = await Inspected(billed: true);
        async Task Refused(UpsertDebitNoteRequest req, HttpStatusCode code, string because) =>
            (await s.C.PostAsJsonAsync("/api/debit-notes", req)).StatusCode.Should().Be(code, because);

        await Refused(Note(s, "Shortage", (s.LineA, 1, 50)), HttpStatusCode.BadRequest, "unknown kind");
        await Refused(Note(s, RateDifference, (s.LineA, 1, 5)), HttpStatusCode.BadRequest, "a GRN line on a rate-difference note");
        await Refused(Note(s, Rejection, (s.BillLineA, 1, 5)), HttpStatusCode.BadRequest, "a bill line on a rejection note");
        await Refused(Note(s, Rejection, (s.LineA, 1, 50), (s.LineA, 1, 50)), HttpStatusCode.BadRequest, "a line twice");
        await Refused(Note(s, Rejection, (s.LineA, 1, 50)) with { NoteDate = Today.AddDays(1) }, HttpStatusCode.BadRequest, "future date");
        await Refused(Note(s, Rejection, (s.LineA, 1, 50)) with { Reason = "" }, HttpStatusCode.BadRequest, "no reason");
        await Refused(Note(s, Rejection, (s.LineA, 1, 50)) with { VendorId = Guid.NewGuid() }, HttpStatusCode.NotFound, "unknown vendor");
        var other = (await (await s.C.PostAsJsonAsync("/api/vendors", new UpsertVendorRequest("Other Metals"))).Content.ReadFromJsonAsync<VendorDto>())!;
        await Refused(Note(s, Rejection, (s.LineA, 1, 50)) with { VendorId = other.Id }, HttpStatusCode.BadRequest, "another vendor's GRN");
        (await s.C.GetAsync($"/api/debit-notes/debitable?vendorId={s.VendorId}&kind=Shortage")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var draft = await Draft(s, Note(s, Rejection, (s.LineA, 1, 50)));
        (await s.C.PutAsJsonAsync($"/api/debit-notes/{draft.Id}", Note(s, RateDifference, (s.BillLineA, 1, 1))))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "the kind can't change");
        var edited = await s.C.PutAsJsonAsync($"/api/debit-notes/{draft.Id}", Note(s, Rejection, (s.LineA, 2, 45)) with { Remarks = " by road " });
        edited.StatusCode.Should().Be(HttpStatusCode.OK, await edited.Content.ReadAsStringAsync());
        var e = (await edited.Content.ReadFromJsonAsync<DebitNoteDto>())!;
        (e.Lines.Single().Quantity, e.Lines.Single().Rate, e.Remarks).Should().Be((2, 45m, "by road"));
    }

    [Fact]
    public async Task Managers_raise_and_submit_but_cannot_cancel_and_users_have_no_access()
    {
        var owner = await NewOrg();
        var s = await Inspected(owner);
        var manager = await NewUserIn(owner, "Manager");
        var user = await NewUserIn(owner, "User");
        var m = s with { C = manager };

        var note = await Draft(m, Note(s, Rejection, (s.LineA, 2, 50)));
        note.CreatedBy.Should().Be("Manager");
        (await Submit(m, note.Id)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Cancel(m, note.Id)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await manager.DeleteAsync($"/api/debit-notes/{note.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await user.GetAsync("/api/debit-notes")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await user.GetAsync($"/api/debit-notes/debitable?vendorId={s.VendorId}&kind=Rejection")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Another_organization_cannot_see_or_raise()
    {
        var s = await Inspected();
        var note = await Draft(s, Note(s, Rejection, (s.LineA, 1, 50)));
        var other = await NewOrg();
        (await other.GetAsync($"/api/debit-notes/{note.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.PostAsync($"/api/debit-notes/{note.Id}/submit", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.GetFromJsonAsync<List<DebitableLineDto>>($"/api/debit-notes/debitable?vendorId={s.VendorId}&kind=Rejection"))!
            .Should().BeEmpty();
        (await other.PostAsJsonAsync("/api/debit-notes", Note(s, Rejection, (s.LineA, 1, 50)))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
