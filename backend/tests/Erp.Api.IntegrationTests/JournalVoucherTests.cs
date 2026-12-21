using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Xml.Linq;
using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>Journal vouchers, own ledgers, and what both do in the General Ledger and the Tally file.</summary>
[Collection(ApiCollection.Name)]
public class JournalVoucherTests(ApiFactory factory)
{
    private const string Pw = "Passw0rd!", Url = "/api/journal-vouchers";
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330));
    private static string Year => $"from={FinancialYear.StartYear(Today)}-04-01&to={Today:yyyy-MM-dd}";

    private static async Task<T> Ok<T>(HttpResponseMessage res)
    {
        res.IsSuccessStatusCode.Should().BeTrue(await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<T>())!;
    }
    private static async Task Refused(HttpResponseMessage res, string text, HttpStatusCode code = HttpStatusCode.BadRequest)
    {
        res.StatusCode.Should().Be(code);
        (await res.Content.ReadAsStringAsync()).Should().Contain(text);
    }
    private static void Use(HttpClient c, AuthResponse a) => c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", a.AccessToken);
    private async Task<HttpClient> SignIn(string email, string password)
    {
        var c = factory.CreateClient();
        Use(c, await Ok<AuthResponse>(await c.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password))));
        return c;
    }
    private async Task<HttpClient> NewOrg()
    {
        var c = factory.CreateClient();
        Use(c, await Ok<AuthResponse>(await c.PostAsJsonAsync("/api/auth/register",
            new RegisterRequest("Org " + Guid.NewGuid().ToString("N")[..6], $"owner{Guid.NewGuid():N}@x.com", Pw, "Owner"))));
        return c;
    }
    private static async Task BuyPlan(HttpClient c)
    {
        var p = await Ok<PlanPaymentDto>(await c.PostAsJsonAsync("/api/billing/checkout", new CheckoutRequest(PlanCode.ProMax, null)));
        await Ok<PlanPaymentDto>(await c.PostAsync($"/api/billing/payments/{p.Id}/sync", null));
    }
    private static async Task<JournalLedgerDto> Ledger(HttpClient c, string name, string group) =>
        await Ok<JournalLedgerDto>(await c.PostAsJsonAsync($"{Url}/ledgers", new UpsertLedgerAccountRequest(name, group)));
    private static Task<HttpResponseMessage> Post(HttpClient c, params (string Ledger, decimal Debit, decimal Credit)[] lines) =>
        c.PostAsJsonAsync(Url, new CreateJournalVoucherRequest(null, "For the test", lines.Select(l => new JournalLineRequest(l.Ledger, l.Debit, l.Credit)).ToList()));
    private static async Task<Dictionary<string, decimal>> Closing(HttpClient c)
    {
        var t = (await c.GetFromJsonAsync<TrialBalanceDto>($"/api/ledger?{Year}"))!;
        t.ClosingDebit.Should().Be(t.ClosingCredit);
        return t.Rows.ToDictionary(r => r.Name, r => r.Closing);
    }

    [Fact]
    public async Task A_voucher_counts_in_the_ledger_until_it_is_cancelled()
    {
        var c = await NewOrg();   // on Free: no plan needed
        var machine = await Ledger(c, "Machinery", "Fixed Assets");
        var capital = await Ledger(c, "Owner's  capital", "Capital Account");
        capital.Name.Should().Be("Owner's capital");
        var v = await Ok<JournalVoucherDto>(await Post(c, (machine.Key, 900, 0), ("account:Freight Inward", 100.50m, 0), (capital.Key, 0, 1_000.50m)));
        v.Number.Should().Be($"JV/001/{FinancialYear.Label(Today)}");
        v.Total.Should().Be(1_000.50m);
        v.Lines.Select(l => (l.Name, l.Group, l.Debit, l.Credit)).Should().Equal(
            ("Machinery", "Fixed Assets", 900, 0), ("Freight Inward", "Direct Expenses", 100.50m, 0), ("Owner's capital", "Capital Account", 0, 1_000.50m));
        (await Closing(c)).Should().BeEquivalentTo(new Dictionary<string, decimal> { ["Machinery"] = 900, ["Freight Inward"] = 100.50m, ["Owner's capital"] = -1_000.50m });
        var row = (await c.GetFromJsonAsync<LedgerStatementDto>($"/api/ledger/statement?key={capital.Key}&{Year}"))!.Rows.Single();
        row.Should().BeEquivalentTo(new { Type = "Journal", v.Number, Against = "Machinery", Reference = "For the test", Credit = 1_000.50m, Route = $"/accounts/journal-vouchers/{v.Id}" });

        (await c.GetFromJsonAsync<PagedResult<JournalVoucherSummaryDto>>($"{Url}?search=the+test"))!.Items.Should().ContainSingle(x => x.Id == v.Id);
        (await Ok<JournalVoucherDto>(await c.PostAsync($"{Url}/{v.Id}/cancel", null))).Status.Should().Be("Cancelled");
        await Refused(await c.PostAsync($"{Url}/{v.Id}/cancel", null), "already cancelled");
        (await Closing(c)).Should().BeEmpty();
    }

    [Fact]
    public async Task Wrong_vouchers_and_ledgers_are_refused()
    {
        var c = await NewOrg();
        await BuyPlan(c);
        var bank = (await Ok<BankAccountDto>(await c.PostAsJsonAsync("/api/bank-accounts", new UpsertBankAccountRequest("Main bank", BankAccountType.Bank, null, null, null, 0, Today)))).Id;
        var a = (await Ledger(c, "Machinery", "Fixed Assets")).Key;
        const string b = "account:Purchases";
        await Refused(await Post(c, (a, 10, 0), (b, 0, 9.99m)), "must be equal");
        await Refused(await Post(c, (a, 10, 10), (b, 0, 10)), "either a debit or a credit");
        await Refused(await Post(c, (a, 10, 0), (b, 0, 10), (b, 0.004m, 0)), "either a debit or a credit");
        await Refused(await Post(c, (a, 10, 0), (a, 0, 10)), "more than one line");
        await Refused(await Post(c, (a, 10, 0), ("expense:NOTHING", 0, 10)), "Line 2");
        await Refused(await Post(c, (a, 10, 0), ($"bank:{bank}", 0, 10)), "Receipts, Payments");
        (await Post(c, (a, 10, 0))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Post(c, (a, -10, 0), (b, 0, -10))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await Refused(await c.PostAsJsonAsync(Url, new CreateJournalVoucherRequest(Today.AddDays(1), "Later", [new(a, 1, 0), new(b, 0, 1)])), "future");
        (await c.GetFromJsonAsync<JournalLedgersDto>($"{Url}/ledgers"))!.Ledgers.Should().NotContain(l => l.Key.StartsWith("bank:"));

        Task<HttpResponseMessage> Add(string name, string group) => c.PostAsJsonAsync($"{Url}/ledgers", new UpsertLedgerAccountRequest(name, group));
        await Refused(await Add("machinery ", "Fixed Assets"), "already a ledger");
        await Refused(await Add("Sales", "Sales Accounts"), "already a ledger");
        await Refused(await Add("Cash", "Current Assets"), "already a ledger");
        await Refused(await Add("New bank", "Bank Accounts"), "group");

        await Ok<JournalVoucherDto>(await Post(c, (a, 10, 0), (b, 0, 10)));
        await Refused(await c.DeleteAsync($"{Url}/ledgers/{a[7..]}"), "can't be deleted", HttpStatusCode.Conflict);
        var spare = await Ledger(c, "Spare", "Investments");
        (await Ok<JournalLedgerDto>(await c.PutAsJsonAsync($"{Url}/ledgers/{spare.OwnId}", new UpsertLedgerAccountRequest("Shares", "Investments")))).Name.Should().Be("Shares");
        (await c.DeleteAsync($"{Url}/ledgers/{spare.OwnId}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Parties_typed_heads_and_the_tally_file()
    {
        var c = await NewOrg();
        await BuyPlan(c);
        var bank = (await Ok<BankAccountDto>(await c.PostAsJsonAsync("/api/bank-accounts", new UpsertBankAccountRequest("Main bank", BankAccountType.Bank, null, null, null, 1_000, Today)))).Id;
        var customer = (await Ok<CustomerDto>(await c.PostAsJsonAsync("/api/customers", new { name = "Old Friend" }))).Id;
        await Ok<MoneyDto>(await c.PostAsJsonAsync("/api/payments", new RecordMoneyRequest(bank, Today, null, "Lathe", null, "NEFT", null, 300, null, [])));
        (await Closing(c))["Lathe"].Should().Be(300);
        var early = await Ok<JournalVoucherDto>(await Post(c, ("expense:LATHE", 50, 0), ($"customer:{customer}", 0, 50)));

        // A ledger of the same name takes over what was typed, and the voucher made before it.
        var lathe = await Ledger(c, "lathe", "Fixed Assets");
        (await c.GetFromJsonAsync<JournalLedgersDto>($"{Url}/ledgers"))!.Ledgers.Where(l => l.Name.Equals("lathe", StringComparison.OrdinalIgnoreCase)).Should().ContainSingle().Which.Key.Should().Be(lathe.Key);
        (await Ok<JournalVoucherDto>(await c.GetAsync($"{Url}/{early.Id}"))).Lines[0].Ledger.Should().Be(lathe.Key);
        var capital = await Ledger(c, "Capital", "Capital Account");
        await Ok<JournalVoucherDto>(await Post(c, ("opening-difference", 1_000, 0), (capital.Key, 0, 1_000)));
        (await Closing(c)).Where(x => x.Value != 0).Should().BeEquivalentTo(new Dictionary<string, decimal> { ["Main bank"] = 700, ["lathe"] = 350, ["Old Friend"] = -50, ["Capital"] = -1_000 });
        await Refused(await c.DeleteAsync($"/api/customers/{customer}"), "journal vouchers", HttpStatusCode.Conflict);

        var day = $"from={Today:yyyy-MM-dd}&to={Today:yyyy-MM-dd}";
        var preview = (await c.GetFromJsonAsync<TallyPreviewDto>($"/api/tally?{day}"))!;
        preview.Types.Select(t => (t.Type, t.Count)).Should().BeEquivalentTo([("Journal", 1), ("Payment", 1)]);
        preview.Problems.Should().ContainSingle().Which.Message.Should().StartWith("1 journal voucher for opening balances left out");
        preview.Ledgers.Should().Contain(new TallyLedgerDto("lathe", "Fixed Assets")).And.Contain(new TallyLedgerDto("Old Friend", "Sundry Debtors"));
        var journal = XDocument.Parse((await c.GetFromJsonAsync<ExportFileDto>($"/api/tally/file?kind=vouchers&{day}"))!.Content)
            .Descendants("VOUCHER").Single(v => (string)v.Attribute("VCHTYPE")! == "Journal").Elements("ALLLEDGERENTRIES.LIST").ToList();
        journal.Select(e => ((string)e.Element("LEDGERNAME")!, (string)e.Element("AMOUNT")!, (string?)e.Element("BILLALLOCATIONS.LIST")?.Element("NAME"))).Should().Equal(
            ("lathe", "-50.00", null), ("Old Friend", "50.00", early.Number));
    }

    [Fact]
    public async Task Demo_capital_clears_the_difference_and_rights_hold()
    {
        var gst = await SignIn(GstDemoData.Email, GstDemoData.Password);
        var closing = await Closing(gst);
        closing["Difference in opening balances"].Should().Be(0);
        closing["Owner's capital"].Should().Be(-260_000);
        closing["Provision for audit fees"].Should().Be(-10_000);
        var id = (await gst.GetFromJsonAsync<PagedResult<JournalVoucherSummaryDto>>(Url))!.Items[0].Id;

        var own = await NewOrg();
        (await own.GetAsync($"{Url}/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await own.PostAsync($"{Url}/{id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var theirs = (await gst.GetFromJsonAsync<JournalLedgersDto>($"{Url}/ledgers"))!.Ledgers.First(l => l.OwnId is not null).Key;
        await Refused(await Post(own, (theirs, 5, 0), ("account:Sales", 0, 5)), "Line 1");

        async Task<HttpClient> User(string role)
        {
            var email = $"{role.ToLowerInvariant()}{Guid.NewGuid():N}@x.com";
            (await own.PostAsJsonAsync("/api/users", new CreateUserRequest(email, role, Pw, role))).StatusCode.Should().Be(HttpStatusCode.Created);
            return await SignIn(email, Pw);
        }
        var manager = await User("Manager");
        var v = await Ok<JournalVoucherDto>(await Post(manager, ("account:Purchases", 5, 0), ("account:Sales", 0, 5)));
        (await manager.PostAsync($"{Url}/{v.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await (await User("User")).GetAsync(Url)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
