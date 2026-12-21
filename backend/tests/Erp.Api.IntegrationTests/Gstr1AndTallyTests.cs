using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Erp.Api.Contracts;
using Erp.Api.Data;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>GSTR-1 and Tally Upload over the GST demo data (see <see cref="GstDemoData"/>); the expected figures are worked out by hand.</summary>
[Collection(ApiCollection.Name)]
public class Gstr1AndTallyTests(ApiFactory factory)
{
    private static readonly DateOnly ThisMonth = new(Today.Year, Today.Month, 1);
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330));
    private static readonly DateOnly Last = ThisMonth.AddMonths(-1);
    private static string Month(DateOnly d) => d.ToString("yyyy-MM");
    private static string Range => $"from={Last:yyyy-MM-dd}&to={ThisMonth.AddDays(-1):yyyy-MM-dd}";

    private async Task<HttpClient> SignIn(string email = GstDemoData.Email, string password = GstDemoData.Password)
    {
        var c = factory.CreateClient();
        var res = await c.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password));
        res.EnsureSuccessStatusCode();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await res.Content.ReadFromJsonAsync<AuthResponse>())!.AccessToken);
        return c;
    }

    [Fact]
    public async Task Gstr1_puts_every_document_in_its_table()
    {
        var c = await SignIn();
        var r = (await c.GetFromJsonAsync<Gstr1Dto>($"/api/gstr1?month={Month(Last)}"))!;

        r.Problems.Where(p => p.Severity == "Error").Should().BeEmpty();
        r.CanDownload.Should().BeTrue();
        r.Sections.Select(s => (s.Key, s.Documents, s.Taxable, s.Igst, s.Cgst, s.Sgst)).Should().BeEquivalentTo(new[]
        {
            ("b2b", 3, 148_530m, 13_235.40m, 5_580m, 5_580m),       // 68,000 + 73,530 + 7,000 of labour
            ("b2cl", 1, 130_000m, 23_400m, 0m, 0m),
            ("exp", 2, 124_269.50m, 2_316.90m, 0m, 0m),            // 77,931.50 under LUT + 46,338 with IGST
            ("b2cs", 3, 11_900m, 475m, 151m, 151m),                // 3,800 + 9,500 less the return of 1,400
            ("nil", 1, 1_500m, 0m, 0m, 0m),
            ("cdnr", 1, 5_000m, 0m, 450m, 450m),
            ("cdnur", 1, 5_000m, 900m, 0m, 0m),
        });
        r.Total.Taxable.Should().Be(148_530 + 130_000 + 124_269.50m + 11_900 + 1_500 - 5_000 - 5_000);
        r.Hsn.Sum(h => h.Taxable).Should().Be(r.Total.Taxable, "table 12 covers the same supplies");
        r.Hsn.Sum(h => h.Igst + h.Cgst + h.Sgst).Should().Be(r.Total.Igst + r.Total.Cgst + r.Total.Sgst);
        r.Hsn.Single(h => h.Hsn == "998898").Should().BeEquivalentTo(new { Registered = true, Unit = "NA", Quantity = 0, Taxable = 7_000m });
        r.Series.Should().Contain(s => s.Kind == "Sales Invoice" && s.From == "SI-00001" && s.Total == 9 && s.Cancelled == 1);
        r.Series.Should().Contain(s => s.Kind == "Credit Note" && s.Total == 3);
    }

    [Fact]
    public async Task Gstr1_file_has_the_portals_fields()
    {
        var c = await SignIn();
        var f = (await c.GetFromJsonAsync<ExportFileDto>($"/api/gstr1/file?month={Month(Last)}"))!;
        f.FileName.Should().Be($"GSTR1_27AAACD0000A1ZV_{Last:MMyyyy}.json");
        var j = JsonNode.Parse(f.Content)!;
        ((string)j["gstin"]!).Should().Be("27AAACD0000A1ZV");
        ((string)j["fp"]!).Should().Be(Last.ToString("MMyyyy"));
        var inv = j["b2b"]!.AsArray().Single(x => (string)x!["ctin"]! == "29AAACK2222C1Z4")!["inv"]![0]!;
        ((string)inv["idt"]!).Should().Be(Last.ToString("dd-MM-yyyy"));
        ((string)inv["pos"]!).Should().Be("29");
        ((decimal)inv["val"]!).Should().Be(86_765);
        inv["itms"]![0]!.ToJsonString().Should().Be("""{"num":1801,"itm_det":{"txval":73530,"rt":18,"iamt":13235.4,"csamt":0}}""");
        ((string)j["b2cl"]![0]!["pos"]!).Should().Be("24");
        j["exp"]!.AsArray().Select(x => (string)x!["exp_typ"]!).Should().BeEquivalentTo("WPAY", "WOPAY");
        ((string)j["exp"]!.AsArray().Single(x => (string)x!["exp_typ"]! == "WOPAY")!["inv"]![0]!["sbpcode"]!).Should().Be("INNSA1");
        ((string)j["cdnr"]![0]!["nt"]![0]!["ntty"]!).Should().Be("C");
        ((string)j["cdnur"]![0]!["typ"]!).Should().Be("B2CL");
        j["nil"]!["inv"]![0]!.ToJsonString().Should().Be("""{"sply_ty":"INTRAB2C","nil_amt":1500,"expt_amt":0,"ngsup_amt":0}""");
        j["doc_issue"]!["doc_det"]!.AsArray().Select(x => (int)x!["doc_num"]!).Should().Equal(1, 5);
        j["hsn"]!["hsn_b2b"]!.AsArray().Should().NotBeEmpty();
        j["hsn"]!["hsn_b2c"]!.AsArray().Should().NotBeEmpty();
    }

    [Fact]
    public async Task Mistakes_are_listed_and_stop_the_file()
    {
        var c = await SignIn();
        var r = (await c.GetFromJsonAsync<Gstr1Dto>($"/api/gstr1?month={Month(ThisMonth)}"))!;
        r.CanDownload.Should().BeFalse();
        r.Problems.Where(p => p.Severity == "Error").Select(p => p.Message).Should().BeEquivalentTo(
            "Gasket kit has no valid HSN / SAC code (4, 6 or 8 digits) on this document.", "The customer's GSTIN 27AAACP1111B1Z is not valid.");
        r.Problems.Where(p => p.Severity == "Error").Should().OnlyContain(p => p.Route!.StartsWith("/sales/invoices/"));
        (await c.GetAsync($"/api/gstr1/file?month={Month(ThisMonth)}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await c.GetAsync($"/api/gstr1?month={Month(ThisMonth.AddMonths(1))}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await c.GetAsync("/api/gstr1?month=nonsense")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Tally_vouchers_balance_and_every_ledger_they_use_is_in_the_masters_file()
    {
        var c = await SignIn();
        var p = (await c.GetFromJsonAsync<TallyPreviewDto>($"/api/tally?{Range}"))!;
        p.Types.Should().BeEquivalentTo(new[]
        {
            new { Type = "Sales", Count = 9 }, new { Type = "Credit Note", Count = 3 }, new { Type = "Purchase", Count = 2 }, new { Type = "Debit Note", Count = 1 },
            new { Type = "Receipt", Count = 1 }, new { Type = "Payment", Count = 2 }, new { Type = "Contra", Count = 1 },
        });
        p.Types.Single(t => t.Type == "Purchase").Total.Should().Be(137_706 + 35_400);   // 1,15,200 + freight 1,500 + 18% IGST; rent 30,000 + 18%
        p.Types.Single(t => t.Type == "Debit Note").Total.Should().Be(2_832);

        var masters = XDocument.Parse((await c.GetFromJsonAsync<ExportFileDto>($"/api/tally/file?kind=masters&{Range}"))!.Content);
        var ledgers = masters.Descendants("LEDGER").ToDictionary(l => (string)l.Attribute("NAME")!, l => (string)l.Element("PARENT")!);
        ledgers["Karnataka Irrigation Ltd"].Should().Be("Sundry Debtors");
        ledgers["Chennai Steel Mills"].Should().Be("Sundry Creditors");
        ledgers["Output IGST"].Should().Be("Duties & Taxes");

        var vouchers = XDocument.Parse((await c.GetFromJsonAsync<ExportFileDto>($"/api/tally/file?kind=vouchers&{Range}"))!.Content).Descendants("VOUCHER").ToList();
        vouchers.Should().HaveCount(19);
        foreach (var v in vouchers)
        {
            var entries = v.Elements("ALLLEDGERENTRIES.LIST").ToList();
            entries.Sum(e => (decimal)e.Element("AMOUNT")!).Should().Be(0, "Tally refuses a voucher whose debits and credits differ");
            entries.Should().OnlyContain(e => ((decimal)e.Element("AMOUNT")! < 0) == ((string)e.Element("ISDEEMEDPOSITIVE")! == "Yes"));
            entries.Should().OnlyContain(e => ledgers.ContainsKey((string)e.Element("LEDGERNAME")!));
        }
        decimal Amount(string number, string ledger) => (decimal)vouchers.Single(v => (string)v.Element("VOUCHERNUMBER")! == number)
            .Elements("ALLLEDGERENTRIES.LIST").Single(e => (string)e.Element("LEDGERNAME")! == ledger).Element("AMOUNT")!;
        Amount("SI-00002", "Karnataka Irrigation Ltd").Should().Be(-86_765);    // the customer owes: debit
        Amount("SI-00002", "Sales").Should().Be(73_530);
        Amount("SI-00002", "Rounded Off").Should().Be(-0.40m);
        (await c.GetAsync("/api/tally?from=2026-02-01&to=2026-01-01")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Tally_gets_receipts_payments_transfers_and_expense_bills_against_the_right_bills()
    {
        var c = await SignIn();
        var range = $"from={Last:yyyy-MM-dd}&to={Today:yyyy-MM-dd}";
        var p = (await c.GetFromJsonAsync<TallyPreviewDto>($"/api/tally?{range}"))!;
        p.Problems.Should().Contain(x => x.Severity == "Warning" && x.Message.Contains("TDS"));
        p.Ledgers.Should().Contain([new("HDFC Current", "Bank Accounts"), new("Cash box", "Cash-in-Hand"), new("Rent", "Indirect Expenses"),
            new("Bank charges", "Indirect Expenses"), new("Interest received", "Indirect Incomes"), new("Bhosari Estates", "Sundry Creditors"),
            new("TDS and Deductions by Customers", "Current Assets"), new("TDS and Deductions from Vendors", "Current Liabilities")]);
        foreach (var kind in new[] { "Receipt", "Payment" })   // the preview's links open the documents
            foreach (var v in p.Vouchers.Where(v => v.Type == kind))
                v.Route.Should().Be($"/cash-flow/{kind.ToLowerInvariant()}s/{v.Id}");

        var vouchers = XDocument.Parse((await c.GetFromJsonAsync<ExportFileDto>($"/api/tally/file?kind=vouchers&{range}"))!.Content).Descendants("VOUCHER").ToList();
        // "ledger amount [bill type name amount, …]" of every entry, in the file's order.
        string[] Entries(string type, string reference) => vouchers
            .Single(v => (string)v.Attribute("VCHTYPE")! == type && (string)v.Element("REFERENCE")! == reference).Elements("ALLLEDGERENTRIES.LIST")
            .Select(e => $"{(string)e.Element("LEDGERNAME")!} {(string)e.Element("AMOUNT")!}" + string.Concat(e.Elements("BILLALLOCATIONS.LIST")
                .Select(b => $" [{(string)b.Element("BILLTYPE")!} {(string)b.Element("NAME")!} {(string)b.Element("AMOUNT")!}]"))).ToArray();

        Entries("Receipt", "UTR0001").Should().Equal("Karnataka Irrigation Ltd 86765.00 [Agst Ref SI-00002 86765.00]", "HDFC Current -86765.00");
        var part = Entries("Receipt", "UTR0002");   // 2% TDS on the labour invoice: both its 8,260 and the invoice's 51,880 leave the customer's account
        part[0].Should().StartWith("Pune Pumps Pvt Ltd 60140.00 ").And.Contain(" 8260.00]").And.Contain("[Agst Ref SI-00001 51880.00]");
        part[1..].Should().Equal("HDFC Current -60000.00", "TDS and Deductions by Customers -140.00");
        Entries("Receipt", "UPI0003")[0].Should().MatchRegex(@"^Anand Farms 25000\.00 \[Advance RCT/\d+/\d{4}-\d\d 25000\.00\]$");
        Entries("Purchase", "BE/112").Should().Equal("Bhosari Estates 35400.00 [New Ref BE/112 35400.00]", "Rent -30000.00", "Input CGST -2700.00", "Input SGST -2700.00");
        Entries("Payment", "UTR0005").Should().Equal("Bhosari Estates -35400.00 [Agst Ref BE/112 -35400.00]", "HDFC Current 32400.00", "TDS and Deductions from Vendors 3000.00");
        Entries("Contra", "000418").Should().Equal("Cash box -15000.00", "HDFC Current 15000.00");

        // Every "Agst Ref" names a bill that party has in Tally, or Tally would show it as a new one.
        IEnumerable<(string, string)> Bills(string type) => vouchers.SelectMany(v => v.Elements("ALLLEDGERENTRIES.LIST")).SelectMany(e => e.Elements("BILLALLOCATIONS.LIST")
            .Where(b => (string)b.Element("BILLTYPE")! == type).Select(b => ((string)e.Element("LEDGERNAME")!, (string)b.Element("NAME")!)));
        Bills("New Ref").Should().Contain(Bills("Agst Ref"));
        // The bank ledger moves by what the ERP's own statement says: 2,74,579 less the opening 2,50,000.
        vouchers.SelectMany(v => v.Elements("ALLLEDGERENTRIES.LIST")).Where(e => (string)e.Element("LEDGERNAME")! == "HDFC Current")
            .Sum(e => (decimal)e.Element("AMOUNT")!).Should().Be(-24_579);
    }

    [Fact]
    public async Task Both_need_the_plan_and_stay_inside_the_organization()
    {
        var demo = await SignIn("admin@demo.com", "Admin@123");
        (await demo.GetAsync($"/api/gstr1?month={Month(Last)}")).StatusCode.Should().Be(HttpStatusCode.PaymentRequired);
        (await demo.GetAsync($"/api/gstr1/file?month={Month(Last)}")).StatusCode.Should().Be(HttpStatusCode.PaymentRequired);
        (await demo.GetAsync($"/api/tally?{Range}")).StatusCode.Should().Be(HttpStatusCode.PaymentRequired);
        (await demo.GetAsync($"/api/tally/file?kind=vouchers&{Range}")).StatusCode.Should().Be(HttpStatusCode.PaymentRequired);
        var staff = await SignIn("staff@demo.com", "Staff@1234");
        (await staff.GetAsync($"/api/gstr1?month={Month(Last)}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await staff.GetAsync($"/api/tally?{Range}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await factory.CreateClient().GetAsync($"/api/gstr1?month={Month(Last)}")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
