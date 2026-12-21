using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Services;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Erp.Api.UnitTests;

/// <summary>Plan rules, the Razorpay and ClearTax clients (against a fake server) and the GST data of an invoice.</summary>
public class PlansAndGstTests
{
    private sealed class Fake(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Request;
        public string Sent = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Request = r;
            Sent = r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    // ---------------- plans ----------------

    [Fact]
    public void Plans_unlock_their_features_and_unbuilt_bundles_are_not_for_sale()
    {
        PlanBundle.Unlocks(PlanCode.Free, null).Should().BeEmpty();
        PlanBundle.Unlocks(PlanCode.Pro, PlanBundle.GstDocuments).Should().BeEquivalentTo(PlanFeature.EWayBill, PlanFeature.EInvoice);
        PlanBundle.Unlocks(PlanCode.Pro, PlanBundle.GstFiling).Should().BeEquivalentTo(PlanFeature.Gstr1, PlanFeature.TallyUpload);
        PlanBundle.Unlocks(PlanCode.Pro, null).Should().BeEmpty();
        PlanBundle.Unlocks(PlanCode.ProMax, null).Should().BeEquivalentTo(PlanFeature.All);
        PlanBundle.IsAvailable(PlanBundle.GstDocuments).Should().BeTrue();
        PlanBundle.IsAvailable(PlanBundle.GstFiling).Should().BeTrue();
        PlanFeature.Available.Should().BeEquivalentTo(PlanFeature.All, "nothing is sold as coming soon");
    }

    [Fact]
    public void Configuration_reads_the_flat_variables_and_refuses_an_unencrypted_gsp()
    {
        static IConfiguration Cfg(params (string, string)[] v) =>
            new ConfigurationBuilder().AddInMemoryCollection(v.Select(x => new KeyValuePair<string, string?>(x.Item1, x.Item2))).Build();
        var b = BillingOptions.FromConfiguration(Cfg(("RAZORPAY_KEY_ID", "rzp_test_1"), ("RAZORPAY_KEY_SECRET", "s"), ("APP_URL", ""),
            ("Cors:Origins:0", "https://erp.test/,https://other.test")));
        b.Should().BeEquivalentTo(new { HasKeys = true, UsesTestKeys = true, AllowTestKeysInProduction = false, AppUrl = "https://erp.test", ProPrice = 999m, ProMaxPrice = 2499m });
        BillingOptions.FromConfiguration(Cfg(("RAZORPAY_ALLOW_TEST_KEYS", " TRUE "))).AllowTestKeysInProduction.Should().BeTrue();
        BillingOptions.FromConfiguration(Cfg(("RAZORPAY_ALLOW_TEST_KEYS", "yes"))).AllowTestKeysInProduction.Should().BeFalse(); // only "true" opens it
        GspOptions.FromConfiguration(Cfg(("GSP_BASE_URL", "https://api-sandbox.example/"))).Should().BeEquivalentTo(new { BaseUrl = "https://api-sandbox.example", IsSandbox = true });
        FluentActions.Invoking(() => GspOptions.FromConfiguration(Cfg(("GSP_BASE_URL", "http://x.test")))).Should().Throw<InvalidOperationException>();
    }

    // ---------------- Razorpay ----------------

    private static RazorpayGateway Razorpay(Fake f) =>
        new(new HttpClient(f), new BillingOptions { RazorpayKeyId = "rzp_test_k", RazorpayKeySecret = "sec" }, NullLogger<RazorpayGateway>.Instance);

    [Fact]
    public async Task Razorpay_creates_a_link_in_paise_and_reads_its_state()
    {
        var id = Guid.NewGuid();
        var f = new Fake(HttpStatusCode.OK, """{"id":"plink_1","short_url":"https://rzp.io/i/x","status":"created"}""");
        (await Razorpay(f).CreateLinkAsync(id, 1178.82m, "Pro", "https://erp.test/b", DateTimeOffset.FromUnixTimeSeconds(1800000000), default))
            .Should().Be(new PaymentLink("plink_1", "https://rzp.io/i/x"));
        f.Request!.RequestUri.Should().Be("https://api.razorpay.com/v1/payment_links/");
        f.Request.Headers.Authorization!.ToString().Should().Be("Basic " + Convert.ToBase64String("rzp_test_k:sec"u8));
        var sent = JsonNode.Parse(f.Sent)!;
        ((long)sent["amount"]!).Should().Be(117882);
        ((string)sent["reference_id"]!).Should().Be(id.ToString("N")).And.HaveLength(32);

        f = new Fake(HttpStatusCode.OK, """{"status":"paid","amount_paid":117882,"currency":"INR","reference_id":"r","payments":[{"payment_id":"pay_9"}]}""");
        (await Razorpay(f).GetLinkAsync("plink_1", default)).Should().Be(new PaymentLinkState("paid", 117882, "INR", "r", "pay_9"));
        f = new Fake(HttpStatusCode.OK, """{"status":"created","amount_paid":0,"currency":"INR","reference_id":"r","payments":null}""");
        (await Razorpay(f).GetLinkAsync("plink_1", default)).PaymentId.Should().BeNull();
        await FluentActions.Awaiting(() => Razorpay(new Fake(HttpStatusCode.Unauthorized, "{}")).GetLinkAsync("x", default))
            .Should().ThrowAsync<PaymentGatewayException>();
    }

    [Fact]
    public void Webhook_signature_covers_the_exact_body()
    {
        var body = """{"event":"payment_link.paid"}"""u8.ToArray();
        var good = Convert.ToHexString(HMACSHA256.HashData("whsec"u8, body)).ToLowerInvariant();
        RazorpayGateway.SignatureMatches(body, good, "whsec").Should().BeTrue();
        RazorpayGateway.SignatureMatches([.. body, 32], good, "whsec").Should().BeFalse();
        RazorpayGateway.SignatureMatches(body, good, "other").Should().BeFalse();
        RazorpayGateway.SignatureMatches(body, null, "whsec").Should().BeFalse();
        RazorpayGateway.SignatureMatches(body, good, "").Should().BeFalse();
    }

    // ---------------- ClearTax ----------------

    private static ClearTaxClient ClearTax(Fake f) =>
        new(new HttpClient(f), new GspOptions { BaseUrl = "https://gsp.test" }, NullLogger<ClearTaxClient>.Instance);
    private static readonly GspCaller Caller = new("tok", "27ABCDE1234F1Z5");

    [Fact]
    public async Task ClearTax_registers_an_invoice_and_converts_india_time()
    {
        var f = new Fake(HttpStatusCode.OK, """
            [{"document_status":"IRN_GENERATED","govt_response":{"Success":"Y","AckNo":112010036563310,"AckDt":"2026-12-17 13:38:00","Irn":"abc","SignedQRCode":"ey.qr"}}]
            """);
        var r = await ClearTax(f).GenerateIrnAsync(Caller, new JsonObject { ["Version"] = "1.1" });
        r.Should().Be(new GspResult("abc", "112010036563310", new DateTime(2026, 12, 17, 8, 8, 0, DateTimeKind.Utc), null, "ey.qr"));
        f.Request!.Method.Should().Be(HttpMethod.Put);
        f.Request.RequestUri!.AbsolutePath.Should().Be("/einv/v2/eInvoice/generate");
        f.Request.Headers.GetValues("X-Cleartax-Auth-Token").Should().Equal("tok");
        f.Request.Headers.GetValues("gstin").Should().Equal("27ABCDE1234F1Z5");
        f.Sent.Should().Be("""[{"transaction":{"Version":"1.1"}}]""");
    }

    [Fact]
    public async Task ClearTax_refusals_and_unclear_answers_are_told_apart()
    {
        var refused = new Fake(HttpStatusCode.OK, """[{"govt_response":{"Success":"N","ErrorDetails":[{"error_code":"107","error_message":"Bad PIN"}]}}]""");
        await FluentActions.Awaiting(() => ClearTax(refused).GenerateEWayBillAsync(Caller, [], true)).Should().ThrowAsync<GspRejectedException>().WithMessage("Bad PIN");
        refused.Request!.Method.Should().Be(HttpMethod.Post);
        await FluentActions.Awaiting(() => ClearTax(new Fake(HttpStatusCode.Unauthorized, "")).GenerateIrnAsync(Caller, [])).Should().ThrowAsync<GspRejectedException>();
        await FluentActions.Awaiting(() => ClearTax(new Fake(HttpStatusCode.BadGateway, "")).GenerateIrnAsync(Caller, [])).Should().ThrowAsync<GspUnknownException>();
        await FluentActions.Awaiting(() => ClearTax(new Fake(HttpStatusCode.OK, "<html>")).GenerateIrnAsync(Caller, [])).Should().ThrowAsync<GspUnknownException>();
        await FluentActions.Awaiting(() => ClearTax(new Fake(HttpStatusCode.OK, "[{}]")).GenerateIrnAsync(Caller, [])).Should().ThrowAsync<GspUnknownException>();
    }

    [Fact]
    public async Task ClearTax_e_way_bill_without_irn_and_cancellations()
    {
        var f = new Fake(HttpStatusCode.OK, """{"ewb_status":"GENERATED","govt_response":{"Success":"Y","EwbNo":321009218808,"EwbDt":"2026-12-17 10:00:00","EwbValidTill":"2026-12-18 23:59:00"}}""");
        (await ClearTax(f).GenerateEWayBillAsync(Caller, [], false)).Should().BeEquivalentTo(new { Number = "321009218808", ValidUntil = new DateTime(2026, 12, 18, 18, 29, 0) });
        f.Request!.RequestUri!.AbsolutePath.Should().Be("/einv/v3/ewaybill/generate");

        f = new Fake(HttpStatusCode.OK, """{"ewbNumber":321009218808,"ewbStatus":"CANCELLED","errorDetails":null}""");
        await ClearTax(f).CancelEWayBillAsync(Caller, "321009218808", 2, "wrong");
        f.Sent.Should().Be("""{"ewbNo":321009218808,"cancelRsnCode":"DATA_ENTRY_MISTAKE","cancelRmrk":"wrong"}""");
        await FluentActions.Awaiting(() => ClearTax(new Fake(HttpStatusCode.OK, """{"ewbStatus":null,"errorDetails":{"error_message":"Too late"}}"""))
            .CancelEWayBillAsync(Caller, "321009218808", 2, "wrong")).Should().ThrowAsync<GspRejectedException>().WithMessage("Too late");

        f = new Fake(HttpStatusCode.OK, """[{"document_status":"IRN_CANCELLED","govt_response":{"Success":"Y"}}]""");
        await ClearTax(f).CancelIrnAsync(Caller, "abc", 3, "gone");
        f.Sent.Should().Be("""[{"irn":"abc","CnlRsn":"3","CnlRem":"gone"}]""");
    }

    private static readonly string Irn64 = new('a', 64);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]   // Desc sent as JSON text
    public async Task ClearTax_duplicate_irn_names_the_irn_already_registered(bool descAsText)
    {
        var desc = $$"""{"AckNo":112010036563310,"AckDt":"2026-12-17 13:38:00","Irn":"{{Irn64}}"}""";
        var descJson = descAsText ? System.Text.Json.JsonSerializer.Serialize(desc) : desc;
        var f = new Fake(HttpStatusCode.OK, $$$"""
            [{"govt_response":{"Success":"N","ErrorDetails":[{"error_code":"2150","error_message":"Duplicate IRN"}],
              "InfoDtls":[{"InfCd":"DUPIRN","Desc":{{{descJson}}}}]}}]
            """);
        var e = (await FluentActions.Awaiting(() => ClearTax(f).GenerateIrnAsync(Caller, [])).Should().ThrowAsync<GspRejectedException>()).Which;
        e.Message.Should().Be("Duplicate IRN");
        e.Existing.Should().Be(new GspResult(Irn64, "112010036563310", new DateTime(2026, 12, 17, 8, 8, 0, DateTimeKind.Utc), null, null));
    }

    [Fact]
    public async Task ClearTax_refusals_without_duplicate_details_name_no_document()
    {
        var plain = new Fake(HttpStatusCode.OK, """[{"govt_response":{"Success":"N","ErrorDetails":[{"error_message":"Duplicate IRN"}]}}]""");
        (await FluentActions.Awaiting(() => ClearTax(plain).GenerateIrnAsync(Caller, [])).Should().ThrowAsync<GspRejectedException>()).Which.Existing.Should().BeNull();
        var odd = new Fake(HttpStatusCode.OK, """[{"govt_response":{"Success":"N","ErrorDetails":[{"error_message":"Duplicate IRN"}],"InfoDtls":[{"InfCd":"DUPIRN","Desc":"not json"}]}}]""");
        (await FluentActions.Awaiting(() => ClearTax(odd).GenerateIrnAsync(Caller, [])).Should().ThrowAsync<GspRejectedException>()).Which.Existing.Should().BeNull();
        // An e-way bill's duplicate answer never carries the number.
        var ewb = new Fake(HttpStatusCode.OK, $$$"""[{"govt_response":{"Success":"N","ErrorDetails":[{"error_message":"Duplicate"}],"InfoDtls":[{"InfCd":"DUPIRN","Desc":{"Irn":"{{{Irn64}}}"}}]}}]""");
        (await FluentActions.Awaiting(() => ClearTax(ewb).GenerateEWayBillAsync(Caller, [], true)).Should().ThrowAsync<GspRejectedException>()).Which.Existing.Should().BeNull();
    }

    [Theory]
    [InlineData("not base64!")]
    [InlineData("AAAA")]   // valid base64, shorter than nonce + tag
    [InlineData("")]
    public void A_damaged_stored_token_reads_as_unreadable(string stored) =>
        new GspTokenProtector("a-secret-of-at-least-thirty-two-bytes").Unprotect(stored, Guid.NewGuid()).Should().BeNull();

    [Fact]
    public void Tokens_are_encrypted_per_organization()
    {
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        var p = new GspTokenProtector("a-secret-of-at-least-thirty-two-bytes");
        var stored = p.Protect("token-123", a);
        stored.Should().NotContain("token");
        p.Unprotect(stored, a).Should().Be("token-123");
        p.Unprotect(stored, b).Should().BeNull();
        new GspTokenProtector("another-secret-of-thirty-two-bytes!!").Unprotect(stored, a).Should().BeNull();
    }

    // ---------------- invoice data ----------------

    private static readonly CompanyDto Company = new("Maker Ltd", "Plot 1\nMIDC", "Maharashtra", null, null, "27ABCDE1234F1Z5", "Pune", "411019");
    private static readonly Customer Buyer = new() { Name = "Acme", Address = "7 Main Road", City = "Bengaluru", PostalCode = "560001", State = "Karnataka" };
    private static readonly GenerateEWayBillRequest Truck = new("Road", 840, "mh 12-ab 1234");

    [Fact]
    public void A_foreign_customer_state_is_not_taken_for_an_indian_one()
    {
        // "GA" of a customer in the USA is Georgia: a domestic e-invoice has no Indian state for it, and no Goa place of supply.
        var georgia = new Customer { Name = "Acme Inc", Address = "1 Peach St", City = "Atlanta", PostalCode = "560001", State = "GA", Country = "USA" };
        FluentActions.Invoking(() => GstPayloads.Invoice(Invoice("GA", gstin: "30ABCDE1234F1Z5", country: "USA"), Company, georgia))
            .Should().Throw<DomainException>().WithMessage("*no Indian state*");
        // The same code for an Indian customer is Goa.
        var goa = new Customer { Name = "Acme", Address = "1 Beach Rd", City = "Panaji", PostalCode = "403001", State = "GA", Country = "India" };
        GstPayloads.Invoice(Invoice("GA", gstin: "30ABCDE1234F1Z5", country: "India"), Company, goa)["BuyerDtls"]!["Stcd"]!.ToString().Should().Be("30");
    }

    private static SalesInvoice Invoice(string state = "Karnataka", string? gstin = "29ABCDE1234F1Z5", string? country = null) => new()
    {
        Number = "SI-00001", InvoiceDate = new DateOnly(2026, 12, 17), BillingName = "Acme Traders", BillingTaxId = gstin, BillingState = state, BillingCountry = country,
        BillingAddress = "7 Main Road\nBengaluru 560001", SubTotal = 1000, DiscountTotal = 100, TaxTotal = 162.05m, RoundOff = -0.05m, GrandTotal = 1062,
        Lines = [new() { LineNo = 1, Quantity = 10, Rate = 100, DiscountPercent = 10, Amount = 900, TaxRate = 18, TaxAmount = 162.05m, Total = 1062.05m,
            HsnCode = "8481", Product = new Product { Name = "Valve", Uom = new Uom { Code = "kg" } } }],
    };

    [Fact]
    public void E_invoice_carries_igst_between_states_and_the_split_within_one()
    {
        var j = GstPayloads.Invoice(Invoice(), Company, Buyer);
        ((string)j["TranDtls"]!["SupTyp"]!).Should().Be("B2B");
        ((string)j["DocDtls"]!["Dt"]!).Should().Be("17/12/2026");
        ((string)j["SellerDtls"]!["Addr1"]!).Should().Be("Plot 1, MIDC");
        ((string)j["BuyerDtls"]!["Pos"]!).Should().Be("29");
        ((int)j["BuyerDtls"]!["Pin"]!).Should().Be(560001);
        var item = j["ItemList"]![0]!;
        ((string)item["Unit"]!).Should().Be("KGS");
        ((decimal)item["Discount"]!).Should().Be(100);
        ((decimal)item["IgstAmt"]!).Should().Be(162.05m);
        ((decimal)j["ValDtls"]!["TotInvVal"]!).Should().Be(1062);

        var local = new Customer { Name = "Acme", Address = "7 Main Road", City = "Mumbai", PostalCode = "400001" };
        j = GstPayloads.Invoice(Invoice("MH", "27ABCDE9999F1Z5"), Company, local);
        ((decimal)j["ValDtls"]!["CgstVal"]!).Should().Be(81.03m);
        ((decimal)j["ValDtls"]!["SgstVal"]!).Should().Be(81.02m);
        ((decimal)j["ValDtls"]!["IgstVal"]!).Should().Be(0);
    }

    [Fact]
    public void Export_e_invoice_uses_the_overseas_codes()
    {
        var inv = Invoice(gstin: null);
        (inv.InvoiceType, inv.CurrencyCode, inv.ExportTaxMode, inv.DestinationCountry) = (InvoiceType.Export, "USD", ExportTaxMode.Lut, "Germany");
        var j = GstPayloads.Invoice(inv, Company, new Customer { Name = "Haus", Address = "Strasse 1", City = "Berlin" });
        ((string)j["TranDtls"]!["SupTyp"]!).Should().Be("EXPWOP");
        j["BuyerDtls"]!.ToJsonString().Should().Contain("\"URP\"").And.Contain("999999").And.Contain("\"Pos\":\"96\"");
        ((string)j["ExpDtls"]!["ForCur"]!).Should().Be("USD");
        GstPayloads.NeedsDeliveryPlace(inv).Should().BeTrue();
        FluentActions.Invoking(() => GstPayloads.EWayBill(Truck, inv, Company, Buyer)).Should().Throw<DomainException>().WithMessage("*e-invoice of this export first*");
    }

    [Fact]
    public void Missing_details_are_named_before_anything_is_sent()
    {
        void Refuses(string expected, SalesInvoice? inv = null, CompanyDto? co = null, Customer? c = null) =>
            FluentActions.Invoking(() => GstPayloads.Invoice(inv ?? Invoice(), co ?? Company, c ?? Buyer)).Should().Throw<DomainException>().WithMessage(expected);
        Refuses("*GSTIN in Settings*", co: Company with { TaxId = null });
        Refuses("*another state*", co: Company with { State = "Gujarat" });
        Refuses("*PIN code in Settings*", co: Company with { PostalCode = null });
        Refuses("*no GSTIN*", Invoice(gstin: null));
        Refuses("*GSTIN belongs to another state*", Invoice("Kerala"));
        Refuses("*PIN code in Master*", c: new Customer { Name = "Acme", Address = "7 Main Road", City = "Bengaluru" });
        var noHsn = Invoice();
        noHsn.Lines[0].HsnCode = null;
        Refuses("*HSN*", noHsn);
    }

    [Fact]
    public void E_way_bill_by_irn_and_on_its_own()
    {
        var j = GstPayloads.EWayBillByIrn("irn1", Truck, Invoice());
        j.ToJsonString().Should().Be("""{"Irn":"irn1","Distance":840,"TransMode":"1","VehNo":"MH12AB1234","VehType":"R"}""");
        // Transporter only: Part A, the vehicle comes later.
        j = GstPayloads.EWayBillByIrn("irn1", new GenerateEWayBillRequest("Road", 0, TransporterId: "29aaacw6288m1zh"), Invoice());
        j.ContainsKey("TransMode").Should().BeFalse();
        ((string)j["TransId"]!).Should().Be("29AAACW6288M1ZH");

        j = GstPayloads.EWayBill(Truck, Invoice(gstin: null), Company, Buyer);
        ((string)j["BuyerDtls"]!["Gstin"]!).Should().Be("URP");
        ((string)j["TransactionType"]!).Should().Be("1");
        ((string)j["TransMode"]!).Should().Be("ROAD");
        ((decimal)j["OtherAmount"]!).Should().Be(-0.05m);

        var elsewhere = Invoice();
        elsewhere.ShippingAddress = "Dock 4, Chennai";
        FluentActions.Invoking(() => GstPayloads.EWayBill(Truck, elsewhere, Company, Buyer)).Should().Throw<DomainException>().WithMessage("*delivered to*");
        j = GstPayloads.EWayBill(Truck with { DeliverTo = new("Dock 4", "Chennai", "600001", "TN") }, elsewhere, Company, Buyer);
        ((string)j["TransactionType"]!).Should().Be("2");
        ((string)j["ExpShipDtls"]!["Stcd"]!).Should().Be("33");
    }

    [Fact]
    public void Transport_details_are_checked()
    {
        void Refuses(GenerateEWayBillRequest r, string expected, SalesInvoice? inv = null) =>
            FluentActions.Invoking(() => GstPayloads.EWayBillByIrn("x", r, inv ?? Invoice())).Should().Throw<DomainException>().WithMessage(expected);
        Refuses(new("Bike", 1), "*Road, Rail*");
        Refuses(new("Road", 1), "*vehicle number*");
        Refuses(new("Road", 1, "?"), "*not valid*");
        Refuses(new("Rail", 1), "*document's number*");
        Refuses(new("Rail", 1, TransportDocNo: "R1", TransportDocDate: new DateOnly(2026, 12, 1)), "*older*");
        var service = Invoice();
        service.Lines[0].HsnCode = "998314";
        Refuses(Truck, "*only services*", service);
    }

    [Theory]
    [InlineData("KG", "KGS"), InlineData("nos", "NOS"), InlineData("Pc", "PCS"), InlineData(null, "NOS"), InlineData("Coil", "OTH")]
    public void Units_become_portal_codes(string? uom, string expected) => GstPayloads.Unit(uom).Should().Be(expected);
}
