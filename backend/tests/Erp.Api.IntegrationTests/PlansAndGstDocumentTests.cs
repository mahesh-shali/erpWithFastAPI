using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Erp.Api.Contracts;
using Erp.Api.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Api.IntegrationTests;

/// <summary>Paid plans and the e-invoice / e-way bill they unlock, with a scripted payment provider, GST provider and clock.</summary>
[Collection(ApiCollection.Name)]
public class PlansAndGstDocumentTests(ApiFactory factory)
{
    private const string Pw = "Passw0rd!";
    private static readonly GenerateEWayBillRequest Truck = new("Road", 100, "MH12AB1234");
    private static readonly CancelGstDocumentRequest Mistake = new("Data entry mistake", "wrong item");

    private sealed class Pay : IPaymentGateway
    {
        public string Name => "Fake";
        public bool IsReady => true;
        public bool IsTest { get; set; } = true;
        public readonly Dictionary<string, PaymentLinkState> Links = [];
        public Task<PaymentLink> CreateLinkAsync(Guid reference, decimal total, string description, string returnUrl, DateTimeOffset expiresAt, CancellationToken ct)
        {
            Links["l_" + reference.ToString("N")] = new PaymentLinkState("created", 0, "INR", reference.ToString("N"), null);
            return Task.FromResult(new PaymentLink("l_" + reference.ToString("N"), returnUrl));
        }
        /// <summary>A link the provider doesn't know (e.g. made with other keys) is refused, as Razorpay does.</summary>
        public Task<PaymentLinkState> GetLinkAsync(string linkId, CancellationToken ct) => Links.TryGetValue(linkId, out var state)
            ? Task.FromResult(state) : Task.FromException<PaymentLinkState>(new PaymentGatewayException("The payment provider refused the request. Try again later."));
        public void MarkPaid(Guid id, decimal total) =>
            Links["l_" + id.ToString("N")] = new PaymentLinkState("paid", (long)(total * 100), "INR", id.ToString("N"), "pay_" + id.ToString("N"));
    }

    private sealed class Gsp : IGspClient
    {
        public bool IsConfigured => true;
        public bool IsTest => true;
        public bool IsSimulated => true;
        public Func<Exception?> Fail = () => null;
        public int Calls;
        public bool LastByIrn;
        private Task<GspResult> Answer(string number) { Calls++; return Fail() is { } e ? Task.FromException<GspResult>(e) : Task.FromResult(new GspResult(number, "1", null, null, "qr")); }
        public Task<GspResult> GenerateIrnAsync(GspCaller caller, JsonObject invoice) => Answer(Guid.NewGuid().ToString("N"));
        public Task<GspResult> GenerateEWayBillAsync(GspCaller caller, JsonObject bill, bool byIrn) { LastByIrn = byIrn; return Answer("321009218808"); }
        /// <summary>When set, an IRN cancel says it has started and then waits to be released.</summary>
        public (TaskCompletionSource Started, TaskCompletionSource Release)? HoldCancel;
        public async Task CancelIrnAsync(GspCaller caller, string irn, int reason, string remarks)
        {
            if (HoldCancel is { } h) { h.Started.TrySetResult(); await h.Release.Task; }
            if (Fail() is { } e) throw e;
        }
        public Task CancelEWayBillAsync(GspCaller caller, string number, int reason, string remarks) => Fail() is { } e ? Task.FromException(e) : Task.CompletedTask;
    }

    /// <summary>Moves only the billing services' time, not sign-in tokens.</summary>
    private sealed class Clock : TimeProvider
    {
        public TimeSpan Ahead;
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Ahead;
    }

    private sealed record World(WebApplicationFactory<Program> App, HttpClient Owner, Pay Pay, Gsp Gsp, Clock Clock);

    private async Task<World> NewWorld()
    {
        var (pay, gsp, clock) = (new Pay(), new Gsp(), new Clock());
        var app = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddSingleton<IPaymentGateway>(pay);
            s.AddSingleton<IGspClient>(gsp);
            s.AddSingleton(new BillingOptions { AppUrl = "https://erp.test", RazorpayWebhookSecret = "whsec" });
            s.AddScoped<IBillingService>(p => ActivatorUtilities.CreateInstance<BillingService>(p, (TimeProvider)clock));
            s.AddScoped<IGstDocumentService>(p => ActivatorUtilities.CreateInstance<GstDocumentService>(p, (TimeProvider)clock));
        }));
        var c = app.CreateClient();
        var auth = await Ok<AuthResponse>(await c.PostAsJsonAsync("/api/auth/register",
            new RegisterRequest("Org " + Guid.NewGuid().ToString("N")[..6], $"owner{Guid.NewGuid():N}@x.com", Pw, "Owner")));
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return new World(app, c, pay, gsp, clock);
    }

    private static async Task<HttpClient> NewUser(World w, string role)
    {
        var email = $"{role.ToLowerInvariant()}{Guid.NewGuid():N}@x.com";
        (await w.Owner.PostAsJsonAsync("/api/users", new CreateUserRequest(email, role, Pw, role))).EnsureSuccessStatusCode();
        var c = w.App.CreateClient();
        var auth = await Ok<AuthResponse>(await c.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, Pw)));
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return c;
    }

    private static async Task<T> Ok<T>(HttpResponseMessage res)
    {
        if (!res.IsSuccessStatusCode) throw new Exception($"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return (await res.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task<string> Error(HttpResponseMessage res, HttpStatusCode expected = HttpStatusCode.BadRequest)
    {
        var text = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(expected, text);
        return text;
    }

    private static Task<HttpResponseMessage> Checkout(World w, string plan, string? bundle = null) =>
        w.Owner.PostAsJsonAsync("/api/billing/checkout", new CheckoutRequest(plan, bundle));

    private static async Task<PlanPaymentDto> Buy(World w, string plan, string? bundle = null)
    {
        var p = await Ok<PlanPaymentDto>(await Checkout(w, plan, bundle));
        w.Pay.MarkPaid(p.Id, p.Total);
        return await Ok<PlanPaymentDto>(await w.Owner.PostAsync($"/api/billing/payments/{p.Id}/sync", null));
    }

    private static async Task<BillingDto> Billing(World w) => (await w.Owner.GetFromJsonAsync<BillingDto>("/api/billing"))!;

    /// <summary>A company and customer with everything the portals ask for, and an issued invoice.</summary>
    private static async Task<Guid> IssuedInvoice(HttpClient c, string? gstin = "29ABCDE1234F1Z5")
    {
        (await c.PutAsJsonAsync("/api/company", new UpdateCompanyRequest("Maker Ltd", "Plot 1, MIDC", "Maharashtra", null, null, "27ABCDE1234F1Z5", "Pune", "411019")))
            .EnsureSuccessStatusCode();
        var item = await Ok<ProductDto>(await c.PostAsJsonAsync("/api/products", new UpsertProductRequest("V-" + Guid.NewGuid().ToString("N")[..6], "Valve", null,
            500m, 0, null, "Finished Good", "d", "8481", 18m, 100m, 0)));
        var customer = await Ok<CustomerDto>(await c.PostAsJsonAsync("/api/customers", new UpsertCustomerRequest("Acme Traders", null, "Bengaluru", "India",
            null, null, gstin, "7 Main Road", "Karnataka", "560001", PaymentTermsDays: 30)));
        var store = (await c.GetFromJsonAsync<List<StoreDto>>("/api/stores"))!.Single(s => s.IsDefault).Id;
        var e = await Ok<StockEntryDto>(await c.PostAsJsonAsync("/api/stock-entries",
            new UpsertStockEntryRequest("Receipt", null, null, store, null, [new StockEntryLineRequest(item.Id, 10, 100m)])));
        await Ok<StockEntryDto>(await c.PostAsync($"/api/stock-entries/{e.Id}/submit", null));
        var inv = await Ok<SalesInvoiceDto>(await c.PostAsJsonAsync("/api/sales-invoices", new UpsertSalesInvoiceRequest(customer.Id, null, null, null, store,
            null, null, [new SalesInvoiceLineRequest(null, item.Id, 2, 500m)])));
        await Ok<SalesInvoiceDto>(await c.PostAsync($"/api/sales-invoices/{inv.Id}/submit", null));
        return inv.Id;
    }

    // ---------------- plans ----------------

    [Fact]
    public async Task Test_mode_can_go_back_to_Free_and_live_mode_cannot()
    {
        var w = await NewWorld();
        await Buy(w, "Pro", "gst-filing");
        await Buy(w, "Pro", "gst-filing");   // a renewal that hasn't begun
        var other = await NewWorld();
        await Buy(other, "ProMax");
        (await w.Owner.GetAsync("/api/gstr1?month=2026-11")).StatusCode.Should().NotBe(HttpStatusCode.PaymentRequired);

        w.Pay.IsTest = false;
        await Error(await w.Owner.PostAsync("/api/billing/test/end-plans", null));
        (await Billing(w)).Plan.Should().Be("Pro");
        w.Pay.IsTest = true;
        (await (await NewUser(w, "Manager")).PostAsync("/api/billing/test/end-plans", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var free = await Ok<BillingDto>(await w.Owner.PostAsync("/api/billing/test/end-plans", null));
        free.Should().BeEquivalentTo(new { Plan = "Free", ValidUntil = (DateTime?)null });
        free.Features.Should().NotContain(f => f.Unlocked);
        free.Payments.Should().HaveCount(2).And.OnlyContain(p => p.Status == "Paid");
        (await w.Owner.GetAsync("/api/gstr1?month=2026-11")).StatusCode.Should().Be(HttpStatusCode.PaymentRequired);
        (await Billing(other)).Plan.Should().Be("ProMax");
        // And it can be bought again, with the other option.
        (await Buy(w, "Pro", "gst-documents")).Status.Should().Be("Paid");
        (await Billing(w)).Plan.Should().Be("Pro");
    }

    [Fact]
    public async Task A_plan_starts_only_when_the_provider_says_it_is_paid()
    {
        var w = await NewWorld();
        (await Billing(w)).Should().BeEquivalentTo(new { Plan = "Free", ValidUntil = (DateTime?)null });
        var p = await Ok<PlanPaymentDto>(await Checkout(w, "Pro", "gst-documents"));
        p.Should().BeEquivalentTo(new { Amount = 999m, TaxAmount = 179.82m, Total = 1178.82m, Status = "Created", PaymentUrl = $"https://erp.test/settings/billing?payment={p.Id}" });
        // Asking again before it is paid changes nothing, and a second checkout gives the same page.
        (await Ok<PlanPaymentDto>(await w.Owner.PostAsync($"/api/billing/payments/{p.Id}/sync", null))).Status.Should().Be("Created");
        (await Ok<PlanPaymentDto>(await Checkout(w, "Pro", "gst-documents"))).Id.Should().Be(p.Id);
        // Too little money does not count.
        w.Pay.MarkPaid(p.Id, 1m);
        (await Ok<PlanPaymentDto>(await w.Owner.PostAsync($"/api/billing/payments/{p.Id}/sync", null))).Status.Should().Be("Created");
        (await Billing(w)).Plan.Should().Be("Free");

        w.Pay.MarkPaid(p.Id, p.Total);
        var paid = await Ok<PlanPaymentDto>(await w.Owner.PostAsync($"/api/billing/payments/{p.Id}/sync", null));
        paid.Status.Should().Be("Paid");
        (paid.PeriodEnd - paid.PeriodStart).Should().Be(TimeSpan.FromDays(30));
        var b = await Billing(w);
        b.Plan.Should().Be("Pro");
        b.Features.Where(f => f.Unlocked).Select(f => f.Key).Should().BeEquivalentTo("eway-bill", "e-invoice");
        // A second answer doesn't add a second month.
        (await Ok<PlanPaymentDto>(await w.Owner.PostAsync($"/api/billing/payments/{p.Id}/sync", null))).PeriodEnd.Should().BeCloseTo(paid.PeriodEnd!.Value, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task Renewals_queue_up_upgrades_start_at_once_and_access_ends()
    {
        var w = await NewWorld();
        (await Error(await Checkout(w, "Pro"))).Should().Contain("Choose what Pro");
        (await Error(await Checkout(w, "Pro", "nothing"))).Should().Contain("Choose what Pro");
        (await Error(await Checkout(w, "Free"))).Should().Contain("Choose Pro");
        var first = await Buy(w, "Pro", "gst-documents");
        var second = await Buy(w, "Pro", "gst-documents");
        second.PeriodStart.Should().BeCloseTo(first.PeriodEnd!.Value, TimeSpan.FromMilliseconds(1));
        (await Billing(w)).ValidUntil.Should().BeCloseTo(second.PeriodEnd!.Value, TimeSpan.FromMilliseconds(1));

        var max = await Buy(w, "ProMax");
        max.Total.Should().Be(2948.82m);
        max.PeriodStart.Should().BeBefore(first.PeriodEnd!.Value);
        var b = await Billing(w);
        b.Plan.Should().Be("ProMax");
        b.Features.Should().OnlyContain(f => f.Unlocked);
        (await Error(await Checkout(w, "Pro", "gst-documents"))).Should().Contain("already includes");

        w.Clock.Ahead = TimeSpan.FromDays(31);
        (await Billing(w)).Plan.Should().Be("Pro");
        w.Clock.Ahead = TimeSpan.FromDays(61);
        (await Billing(w)).Plan.Should().Be("Free");
    }

    [Fact]
    public async Task The_webhook_needs_its_signature_and_settles_without_a_user()
    {
        var w = await NewWorld();
        var p = await Ok<PlanPaymentDto>(await Checkout(w, "ProMax"));
        var anonymous = w.App.CreateClient();
        Task<HttpResponseMessage> Send(string body, string secret)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/billing/webhook") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            req.Headers.Add("X-Razorpay-Signature", Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body))).ToLowerInvariant());
            return anonymous.SendAsync(req);
        }
        var body = """{"event":"payment_link.paid","payload":{"payment_link":{"entity":{"id":"LINK","status":"paid"}}}}""".Replace("LINK", $"l_{p.Id:N}");
        (await Send(body, "wrong")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        // The message claims "paid", the provider does not: nothing happens.
        (await Send(body, "whsec")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Billing(w)).Plan.Should().Be("Free");
        w.Pay.MarkPaid(p.Id, p.Total);
        (await Send(body, "whsec")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Billing(w)).Plan.Should().Be("ProMax");
        (await Send("""{"payload":{"payment_link":{"entity":{"id":"unknown"}}}}""", "whsec")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Send("nonsense", "whsec")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_payment_page_the_provider_no_longer_knows_stops_checkout_only_until_it_expires()
    {
        var w = await NewWorld();
        var p = await Ok<PlanPaymentDto>(await Checkout(w, "ProMax"));
        w.Pay.Links.Remove($"l_{p.Id:N}");   // e.g. made with test keys, now asked with live ones

        // It could still be paid: no second page while it can't be checked.
        (await Error(await Checkout(w, "ProMax"), HttpStatusCode.BadGateway)).Should().Contain("refused");
        // Once its time is over it no longer blocks, and its expired page isn't handed out again.
        w.Clock.Ahead = TimeSpan.FromHours(2);
        var next = await Ok<PlanPaymentDto>(await Checkout(w, "ProMax"));
        next.Id.Should().NotBe(p.Id);
        (await Billing(w)).Payments.Single(x => x.Id == p.Id).Status.Should().Be("Expired");
        (await Ok<PlanPaymentDto>(await Checkout(w, "ProMax"))).Id.Should().Be(next.Id);
    }

    [Fact]
    public async Task Billing_is_for_administrators_and_stays_in_its_organization()
    {
        var w = await NewWorld();
        var manager = await NewUser(w, "Manager");
        (await manager.GetAsync("/api/billing")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await manager.PostAsJsonAsync("/api/billing/checkout", new CheckoutRequest("ProMax"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var paid = await Buy(w, "ProMax");
        var other = await NewWorld();
        (await Billing(other)).Plan.Should().Be("Free");
        (await other.Owner.PostAsync($"/api/billing/payments/{paid.Id}/sync", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await w.Owner.PutAsJsonAsync("/api/billing/gsp-token", new SaveGspTokenRequest("secret-token-1"))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await w.Owner.GetStringAsync("/api/billing")).Should().NotContain("secret-token-1").And.Contain("\"hasToken\":true");
        (await Billing(other)).Gsp.HasToken.Should().BeFalse();
        (await w.Owner.DeleteAsync("/api/billing/gsp-token")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Billing(w)).Gsp.HasToken.Should().BeFalse();
    }

    // ---------------- e-invoice and e-way bill ----------------

    [Fact]
    public async Task The_buttons_need_a_plan_then_register_print_and_cancel()
    {
        var w = await NewWorld();
        var c = w.Owner;
        var id = await IssuedInvoice(c);
        var url = $"/api/sales-invoices/{id}";
        (await Error(await c.PostAsync(url + "/e-invoice", null), HttpStatusCode.PaymentRequired)).Should().Contain("not part of your plan");
        (await Error(await c.PostAsJsonAsync(url + "/eway-bill", Truck), HttpStatusCode.PaymentRequired)).Should().Contain("not part of your plan");
        w.Gsp.Calls.Should().Be(0);
        await Buy(w, "Pro", "gst-documents");

        var g = await Ok<InvoiceGstDto>(await c.PostAsync(url + "/e-invoice", null));
        g.EInvoice.Should().BeEquivalentTo(new { Status = "Generated", IsTest = true, SignedQr = "qr" });
        (await Error(await c.PostAsync(url + "/e-invoice", null))).Should().Contain("already has");
        g = await Ok<InvoiceGstDto>(await c.PostAsJsonAsync(url + "/eway-bill", Truck));
        g.EWayBill.Should().BeEquivalentTo(new { Number = "321009218808", Transport = "Road · MH12AB1234 · 100 km" });
        w.Gsp.LastByIrn.Should().BeTrue();
        var print = (await c.GetFromJsonAsync<InvoicePrintDto>(url + "/print"))!;
        print.EInvoice!.Number.Should().Be(g.EInvoice!.Number);
        print.EWayBill!.Number.Should().Be("321009218808");

        // The invoice can't go while the government knows it; the e-way bill goes first.
        (await Error(await c.PostAsync(url + "/cancel", null))).Should().Contain("Cancel the e-way bill and the e-invoice first");
        (await Error(await c.PostAsJsonAsync(url + "/e-invoice/cancel", Mistake))).Should().Contain("e-way bill first");
        // Cancelling works after the plan ran out, but only within 24 hours.
        w.Clock.Ahead = TimeSpan.FromHours(25);
        (await Error(await c.PostAsJsonAsync(url + "/eway-bill/cancel", Mistake))).Should().Contain("24 hours");
        w.Clock.Ahead = TimeSpan.Zero;
        (await Ok<InvoiceGstDto>(await c.PostAsJsonAsync(url + "/eway-bill/cancel", Mistake))).EWayBill!.Status.Should().Be("Cancelled");
        g = await Ok<InvoiceGstDto>(await c.PostAsJsonAsync(url + "/e-invoice/cancel", Mistake));
        g.EInvoice.Should().BeEquivalentTo(new { Status = "Cancelled", CancelReason = "Data entry mistake: wrong item" });
        (await Error(await c.PostAsync(url + "/e-invoice", null))).Should().Contain("never accepts");
        (await Ok<SalesInvoiceDto>(await c.PostAsync(url + "/cancel", null))).Status.Should().Be("Cancelled");
    }

    [Fact]
    public async Task A_refusal_can_be_corrected_and_a_lost_answer_stays_open_until_it_is_settled()
    {
        var w = await NewWorld();
        var c = w.Owner;
        var url = $"/api/sales-invoices/{await IssuedInvoice(c)}";
        await Buy(w, "ProMax");
        w.Gsp.Fail = () => new GspRejectedException("Invalid PIN");
        (await Error(await c.PostAsync(url + "/e-invoice", null))).Should().Contain("Invalid PIN");
        (await c.GetFromJsonAsync<InvoiceGstDto>(url + "/gst"))!.EInvoice.Should().BeEquivalentTo(new { Status = "Failed", Error = "Invalid PIN" });

        w.Gsp.Fail = () => new GspUnknownException("No answer.");
        var g = await Ok<InvoiceGstDto>(await c.PostAsync(url + "/e-invoice", null));
        g.EInvoice!.Status.Should().Be("Pending");
        g.EInvoice.Error.Should().Contain("may have been registered");
        (await Error(await c.PostAsync(url + "/cancel", null))).Should().Contain("Cancel the e-invoice first");
        (await Error(await c.PostAsJsonAsync(url + "/eway-bill", Truck))).Should().Contain("settle that first");
        (await Error(await c.PostAsync(url + "/e-invoice", null), HttpStatusCode.Conflict)).Should().Contain("a moment ago");

        // The retry is a duplicate that names the IRN already registered: that one is ours.
        w.Clock.Ahead = TimeSpan.FromMinutes(2);
        var irn = new string('b', 64);
        w.Gsp.Fail = () => new GspRejectedException("Duplicate IRN", new GspResult(irn, "112010036563310", null, null, null));
        g = await Ok<InvoiceGstDto>(await c.PostAsync(url + "/e-invoice", null));
        g.EInvoice.Should().BeEquivalentTo(new { Status = "Generated", Number = irn, AckNo = "112010036563310", Error = (string?)null });
    }

    [Fact]
    public async Task A_duplicate_answer_without_the_number_does_not_leave_the_document_waiting_for_good()
    {
        var w = await NewWorld();
        var c = w.Owner;
        var url = $"/api/sales-invoices/{await IssuedInvoice(c)}";
        await Buy(w, "ProMax");
        w.Gsp.Fail = () => new GspUnknownException("No answer.");
        (await Ok<InvoiceGstDto>(await c.PostAsync(url + "/e-invoice", null))).EInvoice!.Status.Should().Be("Pending");

        w.Clock.Ahead = TimeSpan.FromMinutes(2);
        w.Gsp.Fail = () => new GspRejectedException("Duplicate IRN");
        (await Error(await c.PostAsync(url + "/e-invoice", null))).Should().Contain("registered already").And.Contain("look it up on the GST portal");
        (await c.GetFromJsonAsync<InvoiceGstDto>(url + "/gst"))!.EInvoice!.Status.Should().Be("Failed");
        // No longer live: it can be sent again, and nothing blocks the invoice any more.
        w.Clock.Ahead = TimeSpan.FromMinutes(4);
        w.Gsp.Fail = () => null;
        (await Ok<InvoiceGstDto>(await c.PostAsync(url + "/e-invoice", null))).EInvoice!.Status.Should().Be("Generated");
    }

    [Fact]
    public async Task A_company_without_a_GSTIN_is_refused_before_anything_is_saved()
    {
        var w = await NewWorld();
        var c = w.Owner;
        var url = $"/api/sales-invoices/{await IssuedInvoice(c)}";
        await Buy(w, "ProMax");
        await Ok<InvoiceGstDto>(await c.PostAsync(url + "/e-invoice", null));
        (await c.PutAsJsonAsync("/api/company", new UpdateCompanyRequest("Maker Ltd", "Plot 1, MIDC", "Maharashtra", null, null, "", "Pune", "411019")))
            .EnsureSuccessStatusCode();

        // The e-way bill by IRN never reads the seller: it used to crash after saving a Pending row that blocked the invoice.
        var calls = w.Gsp.Calls;
        (await Error(await c.PostAsJsonAsync(url + "/eway-bill", Truck))).Should().Contain("GSTIN");
        w.Gsp.Calls.Should().Be(calls);
        (await c.GetFromJsonAsync<InvoiceGstDto>(url + "/gst"))!.EWayBill.Should().BeNull();
    }

    [Fact]
    public async Task An_e_way_bill_waits_while_its_e_invoice_is_being_cancelled()
    {
        var w = await NewWorld();
        var c = w.Owner;
        var url = $"/api/sales-invoices/{await IssuedInvoice(c)}";
        await Buy(w, "ProMax");
        await Ok<InvoiceGstDto>(await c.PostAsync(url + "/e-invoice", null));

        var hold = (Started: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            Release: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        w.Gsp.HoldCancel = hold;
        var cancel = c.PostAsJsonAsync(url + "/e-invoice/cancel", Mistake);
        await hold.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var calls = w.Gsp.Calls;
        var eway = c.PostAsJsonAsync(url + "/eway-bill", Truck);
        await Task.Delay(TimeSpan.FromSeconds(1));
        // While the portal is cancelling the IRN, an e-way bill by that IRN must not be sent.
        w.Gsp.Calls.Should().Be(calls);
        eway.IsCompleted.Should().BeFalse();

        hold.Release.SetResult();
        (await Ok<InvoiceGstDto>(await cancel)).EInvoice!.Status.Should().Be("Cancelled");
        await Ok<InvoiceGstDto>(await eway);
        w.Gsp.LastByIrn.Should().BeFalse();   // made afterwards on its own, not on the cancelled IRN
    }

    [Fact]
    public async Task Two_clicks_at_once_register_one_document()
    {
        var w = await NewWorld();
        var url = $"/api/sales-invoices/{await IssuedInvoice(w.Owner)}";
        await Buy(w, "ProMax");
        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => w.Owner.PostAsync(url + "/e-invoice", null)));
        answers.Count(a => a.IsSuccessStatusCode).Should().Be(1);
        w.Gsp.Calls.Should().Be(1);
    }

    [Fact]
    public async Task Unregistered_customers_get_an_e_way_bill_without_an_e_invoice_and_rights_apply()
    {
        var w = await NewWorld();
        var url = $"/api/sales-invoices/{await IssuedInvoice(w.Owner, gstin: null)}";
        await Buy(w, "Pro", "gst-documents");
        (await Error(await w.Owner.PostAsync(url + "/e-invoice", null))).Should().Contain("no GSTIN");
        var manager = await NewUser(w, "Manager");
        await Ok<InvoiceGstDto>(await manager.PostAsJsonAsync(url + "/eway-bill", Truck));
        w.Gsp.LastByIrn.Should().BeFalse();
        (await manager.PostAsJsonAsync(url + "/eway-bill/cancel", Mistake)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var user = await NewUser(w, "User");
        (await user.GetAsync(url + "/gst")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var other = await NewWorld();
        (await other.Owner.GetAsync(url + "/gst")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_older_client_that_does_not_know_city_and_pin_keeps_them()
    {
        var w = await NewWorld();
        await w.Owner.PutAsJsonAsync("/api/company", new UpdateCompanyRequest("Maker", null, null, null, null, null, "Pune", "411019"));
        var c = await Ok<CompanyDto>(await w.Owner.PutAsJsonAsync("/api/company", new { name = "Maker 2" }));
        c.Should().BeEquivalentTo(new { Name = "Maker 2", City = "Pune", PostalCode = "411019" });
        c = await Ok<CompanyDto>(await w.Owner.PutAsJsonAsync("/api/company", new { name = "Maker 2", city = "", postalCode = "" }));
        c.City.Should().BeNull();
        (await w.Owner.PutAsJsonAsync("/api/company", new { name = "M", postalCode = "12" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
