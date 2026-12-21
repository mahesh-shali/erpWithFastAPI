using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>The General Ledger against the other screens' own figures (demo data), and over the turn of a financial year.</summary>
[Collection(ApiCollection.Name)]
public class GeneralLedgerTests(ApiFactory factory)
{
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330));
    private static DateOnly YearStart(DateOnly d) => new(FinancialYear.StartYear(d), 4, 1);
    private static string Range(DateOnly from, DateOnly to) => $"from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}";

    private static async Task<T> Ok<T>(HttpResponseMessage res)
    {
        res.IsSuccessStatusCode.Should().BeTrue(await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<T>())!;
    }
    private async Task<HttpClient> SignIn(string email, string password)
    {
        var c = factory.CreateClient();
        var auth = await Ok<AuthResponse>(await c.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password)));
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return c;
    }
    private static async Task<TrialBalanceDto> Balance(HttpClient c, DateOnly from, DateOnly to)
    {
        var t = await Ok<TrialBalanceDto>(await c.GetAsync($"/api/ledger?{Range(from, to)}"));
        t.Debit.Should().Be(t.Credit, "every document is booked on both sides");
        t.OpeningDebit.Should().Be(t.OpeningCredit);
        t.ClosingDebit.Should().Be(t.ClosingCredit);
        t.Rows.Where(r => r.Closing != r.Opening + r.Debit - r.Credit).Should().BeEmpty();
        return t;
    }
    private static async Task<LedgerStatementDto> Statement(HttpClient c, string key, DateOnly from, DateOnly to) =>
        await Ok<LedgerStatementDto>(await c.GetAsync($"/api/ledger/statement?key={Uri.EscapeDataString(key)}&{Range(from, to)}"));

    [Fact]
    public async Task Demo_balances_agree_with_the_bank_accounts_and_with_what_is_open()
    {
        var c = await SignIn(GstDemoData.Email, GstDemoData.Password);
        var t = await Balance(c, YearStart(Today), Today);

        foreach (var a in (await c.GetFromJsonAsync<BankAccountsDto>("/api/bank-accounts"))!.Accounts)
            t.Rows.Single(r => r.Key == $"bank:{a.Id}").Closing.Should().Be(a.Balance);

        // A customer's balance is the open invoices less the money not set against one yet; a vendor's likewise, on the credit side.
        async Task Agree(string side, string group, int sign)
        {
            var open = (await c.GetFromJsonAsync<List<OpenItemDto>>($"/api/{side}/open"))!;
            var advances = (await c.GetFromJsonAsync<PagedResult<MoneySummaryDto>>($"/api/{side}?advances=true&pageSize=100"))!.Items.Sum(m => m.Unallocated);
            t.Rows.Where(r => r.Group == group).Sum(r => r.Closing).Should().Be(sign * (open.Sum(o => o.Outstanding) - advances));
        }
        await Agree("receipts", "Sundry Debtors", 1);
        await Agree("payments", "Sundry Creditors", -1);

        // Both GST sides as in GSTR-1 / the bills, and the ledger of one customer, entry by entry.
        var key = t.Rows.Single(r => r.Name == "Karnataka Irrigation Ltd").Key;
        var s = await Statement(c, key, YearStart(Today), Today);
        s.Rows.Select(r => (r.Type, r.Number[..3], r.Against, r.Debit, r.Credit, r.Balance)).Should().Equal(
            ("Sales", "SI-", "Sales", 86_765, 0, 86_765), ("Receipt", "RCT", "HDFC Current", 0, 86_765, 0));
        s.Rows[0].Route.Should().Be($"/sales/invoices/{s.Rows[0].Id}");
        // A later start moves the earlier entries into the opening balance.
        (await Statement(c, key, s.Rows[1].Date, Today)).Opening.Should().Be(86_765);
        var bank = t.Rows.Single(r => r.Name == "HDFC Current");
        (await Statement(c, bank.Key, YearStart(Today), Today)).Rows[0].Should().BeEquivalentTo(new { Type = "Opening balance", Debit = 250_000m, Against = "Difference in opening balances" });
    }

    [Fact]
    public async Task A_new_financial_year_starts_income_and_expenses_at_nothing()
    {
        var c = factory.CreateClient();
        var auth = await Ok<AuthResponse>(await c.PostAsJsonAsync("/api/auth/register",
            new RegisterRequest("Org " + Guid.NewGuid().ToString("N")[..6], $"owner{Guid.NewGuid():N}@x.com", "Passw0rd!", "Owner")));
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        var start = YearStart(Today);
        var last = start.AddDays(-20);
        (await Balance(c, start, Today)).Rows.Should().BeEmpty();

        var plan = await Ok<PlanPaymentDto>(await c.PostAsJsonAsync("/api/billing/checkout", new CheckoutRequest(PlanCode.ProMax, null)));
        await Ok<PlanPaymentDto>(await c.PostAsync($"/api/billing/payments/{plan.Id}/sync", null));
        var bank = (await Ok<BankAccountDto>(await c.PostAsJsonAsync("/api/bank-accounts", new UpsertBankAccountRequest("Bank", BankAccountType.Bank, null, null, null, 1_000, last)))).Id;
        async Task<MoneyDto> Book(string side, string head, decimal amount, DateOnly date) =>
            await Ok<MoneyDto>(await c.PostAsJsonAsync($"/api/{side}", new RecordMoneyRequest(bank, date, null, head, null, "NEFT", null, amount, null, [])));
        await Book("receipts", "Interest", 500, last);
        await Book("payments", "Bank charges", 80, last);
        await Book("receipts", "Capital introduced", 5_000, last);
        await Book("payments", "bank  CHARGES", 20, start);
        var gone = await Book("payments", "Bank charges", 7, start);
        (await c.PostAsync($"/api/payments/{gone.Id}/cancel", null)).IsSuccessStatusCode.Should().BeTrue();

        var old = await Balance(c, YearStart(last), start.AddDays(-1));
        old.Rows.Select(r => (r.Name, r.Closing)).Should().BeEquivalentTo(new[]
        {
            ("Bank", 6_420m), ("Interest", -500m), ("Bank charges", 80m), ("Capital introduced", -5_000m), ("Difference in opening balances", -1_000m),
        });
        var now = await Balance(c, start, Today);
        now.Rows.Select(r => (r.Name, r.Opening, r.Closing)).Should().BeEquivalentTo(new[]
        {
            ("Bank", 6_420m, 6_400m), ("Bank charges", 0m, 20m), ("Profit & Loss A/c", -420m, -420m),
            ("Capital introduced", -5_000m, -5_000m), ("Difference in opening balances", -1_000m, -1_000m),
        }, "the typed head is one ledger whatever its capitals, and cancelled money doesn't count");
        now.Rows.Single(r => r.Name == "Capital introduced").Group.Should().Be("Capital Account");
        (await Statement(c, "profit-and-loss", start, Today)).Should().BeEquivalentTo(new { Opening = -420m, Rows = Array.Empty<LedgerRowDto>() });
        (await Balance(c, YearStart(last), last)).Rows.Single(r => r.Name == "Bank").Opening.Should().Be(0);
        (await Balance(c, last, last)).Rows.Single(r => r.Name == "Bank").Opening.Should().Be(1_000, "the account opens on that day with its balance");

        (await c.GetAsync($"/api/ledger?{Range(last, start)}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await c.GetAsync($"/api/ledger?{Range(Today, Today.AddDays(-1))}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Rights_and_organizations_are_kept_apart()
    {
        var gst = await SignIn(GstDemoData.Email, GstDemoData.Password);
        var key = (await Balance(gst, YearStart(Today), Today)).Rows.Single(r => r.Name == "HDFC Current").Key;
        var demo = await SignIn("admin@demo.com", "Admin@123");
        (await Balance(demo, YearStart(Today), Today)).Rows.Should().NotContain(r => r.Key == key);   // on Free: the ledger needs no plan
        (await demo.GetAsync($"/api/ledger/statement?key={key}&{Range(Today, Today)}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await (await SignIn("lead@demo.com", "Lead@12345")).GetAsync($"/api/ledger?{Range(Today, Today)}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await (await SignIn("staff@demo.com", "Staff@1234")).GetAsync($"/api/ledger?{Range(Today, Today)}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await factory.CreateClient().GetAsync($"/api/ledger?{Range(Today, Today)}")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
