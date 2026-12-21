using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Api.IntegrationTests;

/// <summary>Bank accounts, receipts, payments, expense bills and the statement. The demo figures (<see cref="BankDemoData"/>) are worked out by hand.</summary>
[Collection(ApiCollection.Name)]
public class BankingTests(ApiFactory factory)
{
    private const string Pw = "Passw0rd!";
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330));
    private static readonly DateOnly ThisMonth = new(Today.Year, Today.Month, 1);

    private sealed record World(HttpClient Owner, Guid Account, Guid Vendor);

    private async Task<HttpClient> SignIn(string email, string password)
    {
        var c = factory.CreateClient();
        var auth = await Ok<AuthResponse>(await c.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password)));
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return c;
    }
    private Task<HttpClient> Demo() => SignIn(GstDemoData.Email, GstDemoData.Password);

    private async Task<HttpClient> NewOrg(WebApplicationFactory<Program>? app = null)
    {
        var c = (app ?? factory).CreateClient();
        var auth = await Ok<AuthResponse>(await c.PostAsJsonAsync("/api/auth/register",
            new RegisterRequest("Org " + Guid.NewGuid().ToString("N")[..6], $"owner{Guid.NewGuid():N}@x.com", Pw, "Owner")));
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return c;
    }

    private sealed class Clock : TimeProvider
    {
        public TimeSpan Ahead;
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Ahead;
    }

    /// <summary>Pays for Pro Max with the simulated provider.</summary>
    private static async Task BuyPlan(HttpClient c)
    {
        var p = await Ok<PlanPaymentDto>(await c.PostAsJsonAsync("/api/billing/checkout", new CheckoutRequest(PlanCode.ProMax, null)));
        (await Ok<PlanPaymentDto>(await c.PostAsync($"/api/billing/payments/{p.Id}/sync", null))).Status.Should().Be("Paid");
    }

    /// <summary>A paying organization with a bank account (₹1,000 opening) and a vendor.</summary>
    private async Task<World> NewWorld(WebApplicationFactory<Program>? app = null)
    {
        var c = await NewOrg(app);
        await BuyPlan(c);
        var account = await Ok<BankAccountDto>(await c.PostAsJsonAsync("/api/bank-accounts", Account("Main", 1000)));
        var vendor = await Ok<VendorDto>(await c.PostAsJsonAsync("/api/vendors", new UpsertVendorRequest("Landlord", PaymentTermsDays: 10)));
        return new World(c, account.Id, vendor.Id);
    }

    private static UpsertBankAccountRequest Account(string name, decimal opening = 0) => new(name, "Bank", "HDFC", "50200011112222", "hdfc0001234", opening, Today.AddDays(-30));
    private static CreateExpenseBillRequest Bill(Guid vendor, string no, decimal amount, decimal gst = 18) =>
        new(vendor, "Rent", null, no, Today.AddDays(-5), null, null, [new("Rent", "997212", amount, gst)]);
    private static RecordMoneyRequest Pay(World w, decimal amount, params AllocationRequest[] against) => new(w.Account, null, w.Vendor, null, null, "NEFT", "U1", amount, null, against);
    private static AllocationRequest On(Guid bill, decimal amount, decimal deduction = 0) => new(SettlementKind.ExpenseBill, bill, amount, deduction);
    private static async Task<decimal> Balance(HttpClient c, Guid account) => (await c.GetFromJsonAsync<BankAccountsDto>("/api/bank-accounts"))!.Accounts.Single(a => a.Id == account).Balance;
    private static async Task<decimal> Outstanding(HttpClient c, Guid bill) =>
        (await c.GetFromJsonAsync<SettlementDto>($"/api/payments/settlement/expense-bill/{bill}"))!.Outstanding;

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

    [Fact]
    public async Task Demo_data_adds_up_in_the_accounts_the_statement_and_the_open_lists()
    {
        var c = await Demo();
        var accounts = (await c.GetFromJsonAsync<BankAccountsDto>("/api/bank-accounts"))!;
        accounts.CanRecord.Should().BeTrue();
        accounts.Accounts.Select(a => (a.Name, a.Balance, a.ClearedBalance)).Should().BeEquivalentTo(new[]
            { ("HDFC Current", 274_579m, 289_129m), ("Cash box", 23_150m, 10_000m) });

        var bank = accounts.Accounts.Single(a => a.AccountType == "Bank").Id;
        var s = (await c.GetFromJsonAsync<BankStatementDto>($"/api/bank-transactions?accountId={bank}&from={ThisMonth:yyyy-MM-dd}&to={Today:yyyy-MM-dd}"))!;
        s.Opening.Should().Be(289_129, "250,000 + 86,765 - 32,400 - 236 - 15,000 last month");
        (s.MoneyIn, s.MoneyOut, s.Closing, s.BookBalance, s.BankBalance, s.NotCleared).Should().Be((85_450, 100_000, 274_579, 274_579, 289_129, 4));
        s.Rows[^1].Balance.Should().Be(s.Closing);

        var invoices = (await c.GetFromJsonAsync<List<OpenItemDto>>("/api/receipts/open"))!;
        invoices.Should().NotContain(i => i.Party == "Karnataka Irrigation Ltd", "it is paid in full");
        invoices.Should().NotContain(i => i.Kind == "labour-invoice", "8,120 + 140 TDS settled it");
        invoices.Single(i => i.Party == "Pune Pumps Pvt Ltd" && i.Total == 77_900).Should().BeEquivalentTo(new { Noted = 5_900m, Settled = 51_880m, Outstanding = 20_120m });
        var bills = (await c.GetFromJsonAsync<List<OpenItemDto>>("/api/payments/open"))!;
        bills.Select(b => (b.Kind, b.Total, b.Noted, b.Outstanding)).Should().BeEquivalentTo(new[]
            { ("purchase-bill", 137_706m, 2_832m, 34_874m), ("expense-bill", 12_450m, 0m, 12_450m) });
        var advances = (await c.GetFromJsonAsync<PagedResult<MoneySummaryDto>>("/api/receipts?advances=true"))!;
        advances.Items.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Party = "Anand Farms", Amount = 25_000m, Unallocated = 25_000m });
    }

    [Fact]
    public async Task A_paid_invoice_or_bill_cannot_be_cancelled()
    {
        var c = await Demo();
        foreach (var (list, cancel, kind) in new[] { ("receipts", "sales-invoices", "sales-invoice"), ("receipts", "labour-invoices", "labour-invoice"), ("payments", "purchase-bills", "purchase-bill") })
        {
            var all = (await c.GetFromJsonAsync<PagedResult<MoneySummaryDto>>($"/api/{list}?pageSize=100"))!;
            Guid? document = null;
            foreach (var m in all.Items)
                document ??= (await c.GetFromJsonAsync<MoneyDto>($"/api/{list}/{m.Id}"))!.Allocations.FirstOrDefault(a => a.Kind == kind)?.DocumentId;
            (await Error(await c.PostAsync($"/api/{cancel}/{document}/cancel", null))).Should().Contain("is set against this document");
        }
    }

    [Fact]
    public async Task Bill_part_payment_tds_advance_adjust_and_cancel()
    {
        var w = await NewWorld();
        var c = w.Owner;
        var bill = await Ok<ExpenseBillDto>(await c.PostAsJsonAsync("/api/expense-bills", Bill(w.Vendor, "A-1", 1000.25m)));
        bill.Should().BeEquivalentTo(new { SubTotal = 1000.25m, TaxTotal = 180.05m, RoundOff = -0.30m, GrandTotal = 1180m, Status = "Submitted", DueDate = Today.AddDays(5) });
        bill.Number.Should().StartWith("EXP/001/");
        (await Error(await c.PostAsJsonAsync("/api/expense-bills", Bill(w.Vendor, "a-1", 5)))).Should().Contain("already booked");

        // 400 paid with 100 TDS, 600 more in advance.
        var p = await Ok<MoneyDto>(await c.PostAsJsonAsync("/api/payments", Pay(w, 1000, On(bill.Id, 400, 100))));
        p.Unallocated.Should().Be(600);
        p.Number.Should().StartWith("PMT/001/");
        (await Outstanding(c, bill.Id)).Should().Be(680);
        (await Balance(c, w.Account)).Should().Be(0);

        (await Error(await c.PostAsJsonAsync("/api/payments", Pay(w, 5000, On(bill.Id, 681))))).Should().Contain("Only 680.00");
        (await Error(await c.PostAsJsonAsync("/api/payments", Pay(w, 10, On(bill.Id, 11))))).Should().Contain("only 10.00");
        (await Error(await c.PostAsJsonAsync("/api/payments", Pay(w, 10, On(bill.Id, 5), On(bill.Id, 5))))).Should().Contain("only once");

        // The advance settles the rest: replacing counts the payment's own share as free again.
        p = await Ok<MoneyDto>(await c.PutAsJsonAsync($"/api/payments/{p.Id}/allocations", new AllocateRequest([On(bill.Id, 1000, 180)])));
        p.Unallocated.Should().Be(0);
        (await Outstanding(c, bill.Id)).Should().Be(0);
        (await Error(await c.PostAsync($"/api/expense-bills/{bill.Id}/cancel", null))).Should().Contain(p.Number);

        (await Ok<MoneyDto>(await c.PostAsync($"/api/payments/{p.Id}/cancel", null))).Status.Should().Be("Cancelled");
        (await Outstanding(c, bill.Id)).Should().Be(1180);
        (await Balance(c, w.Account)).Should().Be(1000);
        await Error(await c.PutAsJsonAsync($"/api/payments/{p.Id}/allocations", new AllocateRequest([])));
        (await Ok<ExpenseBillDto>(await c.PostAsync($"/api/expense-bills/{bill.Id}/cancel", null))).Status.Should().Be("Cancelled");
        (await Error(await c.PostAsJsonAsync("/api/payments", Pay(w, 10, On(bill.Id, 10))))).Should().Contain("is cancelled");
        await Ok<ExpenseBillDto>(await c.PostAsJsonAsync("/api/expense-bills", Bill(w.Vendor, "A-1", 5))); // its number is free again
    }

    [Fact]
    public async Task Two_payments_at_the_same_moment_cannot_pay_a_bill_twice()
    {
        var w = await NewWorld();
        var bill = await Ok<ExpenseBillDto>(await w.Owner.PostAsJsonAsync("/api/expense-bills", Bill(w.Vendor, "B-1", 100, 0)));
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => w.Owner.PostAsJsonAsync("/api/payments", Pay(w, 100, On(bill.Id, 100)))));
        results.Count(r => r.IsSuccessStatusCode).Should().Be(1);
        (await Balance(w.Owner, w.Account)).Should().Be(900);
    }

    [Fact]
    public async Task Transfers_ticking_off_and_the_rules_for_accounts()
    {
        var w = await NewWorld();
        var c = w.Owner;
        var cash = await Ok<BankAccountDto>(await c.PostAsJsonAsync("/api/bank-accounts", Account("Cash box") with { AccountType = "Cash" }));
        cash.AccountNo.Should().BeNull("a cash box has no account number");
        await Error(await c.PostAsJsonAsync("/api/bank-accounts", Account("cash BOX")), HttpStatusCode.Conflict);
        var transfer = new TransferRequest(w.Account, cash.Id, Today.AddDays(-2), "Cheque", 300, "1", null);
        (await Error(await c.PostAsJsonAsync("/api/bank-transactions/transfers", transfer with { ToAccountId = w.Account }))).Should().Contain("two different");
        (await Error(await c.PostAsJsonAsync("/api/bank-transactions/transfers", transfer with { Date = Today.AddDays(-31) }))).Should().Contain("starts on");
        (await Error(await c.PostAsJsonAsync("/api/bank-transactions/transfers", transfer with { Date = Today.AddDays(1) }))).Should().Contain("future");
        (await c.PostAsJsonAsync("/api/bank-transactions/transfers", transfer)).EnsureSuccessStatusCode();
        (await Balance(c, w.Account), await Balance(c, cash.Id)).Should().Be((700m, 300m));

        async Task<BankStatementDto> Statement(Guid account) =>
            (await c.GetFromJsonAsync<BankStatementDto>($"/api/bank-transactions?accountId={account}&from={Today.AddDays(-2):yyyy-MM-dd}&to={Today:yyyy-MM-dd}"))!;
        var row = (await Statement(w.Account)).Rows.Single();
        row.Should().BeEquivalentTo(new { Details = "To Cash box", MoneyOut = 300m, MoneyIn = 0m, Balance = 700m });
        (await Error(await c.PutAsJsonAsync($"/api/bank-transactions/{row.Id}/cleared", new ClearRequest(w.Account, Today.AddDays(-3))))).Should().Contain("before its date");
        (await c.PutAsJsonAsync($"/api/bank-transactions/{row.Id}/cleared", new ClearRequest(w.Account, Today))).EnsureSuccessStatusCode();
        (await Statement(w.Account)).Should().BeEquivalentTo(new { BankBalance = 700m, NotCleared = 0 });
        (await Statement(cash.Id)).Should().BeEquivalentTo(new { BankBalance = 0m, NotCleared = 1 }, "each account is ticked off on its own");

        (await Error(await c.PostAsync($"/api/bank-transactions/transfers/{row.Id}/cancel", null))).Should().Contain("take the tick off");
        (await c.PutAsJsonAsync($"/api/bank-transactions/{row.Id}/cleared", new ClearRequest(w.Account, null))).EnsureSuccessStatusCode();
        await Error(await c.PostAsync($"/api/payments/{row.Id}/cancel", null), HttpStatusCode.NotFound); // not a payment
        (await c.PostAsync($"/api/bank-transactions/transfers/{row.Id}/cancel", null)).EnsureSuccessStatusCode();
        (await Balance(c, w.Account)).Should().Be(1000);

        await Error(await c.DeleteAsync($"/api/bank-accounts/{cash.Id}"), HttpStatusCode.Conflict); // even a cancelled transfer keeps it
        await Ok<BankAccountDto>(await c.PutAsJsonAsync($"/api/bank-accounts/{w.Account}", Account("Main", 1000) with { IsActive = false }));
        (await Error(await c.PostAsJsonAsync("/api/payments", Pay(w, 1)))).Should().Contain("inactive");
    }

    [Fact]
    public async Task Other_income_and_direct_expenses_need_a_head_and_no_documents()
    {
        var w = await NewWorld();
        var income = new RecordMoneyRequest(w.Account, null, null, "Interest received", "HDFC", "NEFT", null, 50, null, null);
        var r = await Ok<MoneyDto>(await w.Owner.PostAsJsonAsync("/api/receipts", income));
        r.Should().BeEquivalentTo(new { Head = "Interest received", Party = "HDFC", Unallocated = 0m });
        await Error(await w.Owner.PostAsJsonAsync("/api/receipts", income with { Head = null }));
        await Error(await w.Owner.PostAsJsonAsync("/api/receipts", income with { PartyId = w.Vendor })); // both
        await Error(await w.Owner.PostAsJsonAsync("/api/receipts", income with { Head = null, PartyId = w.Vendor }), HttpStatusCode.NotFound); // a vendor isn't a customer
        await Error(await w.Owner.PostAsJsonAsync("/api/payments", income with { Mode = "Barter" }));
        (await w.Owner.PostAsJsonAsync("/api/payments", income with { Amount = 0 })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Balance(w.Owner, w.Account)).Should().Be(1050);
        (await w.Owner.DeleteAsync($"/api/vendors/{w.Vendor}")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Without_the_plan_nothing_new_can_be_recorded_but_the_books_stay_usable()
    {
        var free = await NewOrg();
        (await free.GetFromJsonAsync<BankAccountsDto>("/api/bank-accounts"))!.CanRecord.Should().BeFalse();
        (await Error(await free.PostAsJsonAsync("/api/bank-accounts", Account("Main")), HttpStatusCode.PaymentRequired)).Should().Contain("Bank transactions");

        var clock = new Clock(); // moves only the billing service's time, not sign-in tokens
        var w = await NewWorld(factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddScoped<IBillingService>(sp => ActivatorUtilities.CreateInstance<BillingService>(sp, (TimeProvider)clock)))));
        var p = await Ok<MoneyDto>(await w.Owner.PostAsJsonAsync("/api/payments", Pay(w, 10)));
        clock.Ahead = TimeSpan.FromDays(31);
        await Error(await w.Owner.PostAsJsonAsync("/api/payments", Pay(w, 10)), HttpStatusCode.PaymentRequired);
        await Error(await w.Owner.PostAsJsonAsync("/api/expense-bills", Bill(w.Vendor, "Z", 1)), HttpStatusCode.PaymentRequired);
        await Error(await w.Owner.PostAsJsonAsync("/api/bank-transactions/transfers", new TransferRequest(w.Account, w.Account, null, "NEFT", 1, null, null)), HttpStatusCode.PaymentRequired);
        (await w.Owner.GetFromJsonAsync<PagedResult<MoneySummaryDto>>("/api/payments"))!.Total.Should().Be(1);
        (await Ok<MoneyDto>(await w.Owner.PostAsync($"/api/payments/{p.Id}/cancel", null))).Status.Should().Be("Cancelled");
    }

    [Fact]
    public async Task Rights_and_organizations_are_kept_apart()
    {
        var w = await NewWorld();
        async Task<HttpClient> User(string role)
        {
            var email = $"u{Guid.NewGuid():N}@x.com";
            (await w.Owner.PostAsJsonAsync("/api/users", new CreateUserRequest(email, role, Pw, role))).EnsureSuccessStatusCode();
            return await SignIn(email, Pw);
        }
        var staff = await User("User");
        foreach (var url in new[] { "bank-accounts", "bank-accounts/lookup", "receipts", "payments", "expense-bills", "payments/open" })
            (await staff.GetAsync($"/api/{url}")).StatusCode.Should().Be(HttpStatusCode.Forbidden, url);
        var manager = await User("Manager");
        var p = await Ok<MoneyDto>(await manager.PostAsJsonAsync("/api/payments", Pay(w, 10)));
        (await manager.PostAsync($"/api/payments/{p.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await manager.PostAsJsonAsync("/api/bank-accounts", Account("Mine"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await (await manager.GetAsync("/api/bank-accounts/lookup")).Content.ReadAsStringAsync()).Should().NotContain("50200011112222");

        var other = await NewWorld();
        var bill = await Ok<ExpenseBillDto>(await other.Owner.PostAsJsonAsync("/api/expense-bills", Bill(other.Vendor, "O-1", 100, 0)));
        await Error(await w.Owner.PostAsJsonAsync("/api/payments", Pay(w, 10, On(bill.Id, 10))), HttpStatusCode.NotFound);
        await Error(await w.Owner.PostAsJsonAsync("/api/payments", Pay(w with { Account = other.Account }, 10)), HttpStatusCode.NotFound);
        await Error(await w.Owner.PostAsJsonAsync("/api/payments", Pay(w with { Vendor = other.Vendor }, 10)), HttpStatusCode.NotFound);
        await Error(await other.Owner.GetAsync($"/api/payments/{p.Id}"), HttpStatusCode.NotFound);
        await Error(await other.Owner.GetAsync($"/api/payments/settlement/sales-invoice/{bill.Id}"), HttpStatusCode.NotFound);

        // Another vendor's bill of the same organization.
        var second = await Ok<VendorDto>(await w.Owner.PostAsJsonAsync("/api/vendors", new UpsertVendorRequest("Other vendor")));
        var theirs = await Ok<ExpenseBillDto>(await w.Owner.PostAsJsonAsync("/api/expense-bills", Bill(second.Id, "S-1", 100, 0)));
        (await Error(await w.Owner.PostAsJsonAsync("/api/payments", Pay(w, 10, On(theirs.Id, 10))))).Should().Contain("belongs to Other vendor");
        await Error(await w.Owner.DeleteAsync($"/api/vendors/{second.Id}"), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task An_expense_bill_keeps_its_tax_split_when_the_vendor_is_edited()
    {
        var w = await NewWorld();
        await Ok<CompanyDto>(await w.Owner.PutAsJsonAsync("/api/company", new UpdateCompanyRequest("Goa Works", null, "Goa", null, null, null)));
        var vendor = await Ok<VendorDto>(await w.Owner.PostAsJsonAsync("/api/vendors", new UpsertVendorRequest("Goa landlord", State: "GA", Country: "India")));
        var bill = await Ok<ExpenseBillDto>(await w.Owner.PostAsJsonAsync("/api/expense-bills", Bill(vendor.Id, "G-1", 1000)));
        bill.IsInterState.Should().BeFalse();

        await Ok<VendorDto>(await w.Owner.PutAsJsonAsync($"/api/vendors/{vendor.Id}", new UpsertVendorRequest("Goa landlord", State: "GA", Country: "USA")));
        (await w.Owner.GetFromJsonAsync<ExpenseBillDto>($"/api/expense-bills/{bill.Id}"))!.IsInterState.Should().BeFalse();
        (await Ok<ExpenseBillDto>(await w.Owner.PostAsJsonAsync("/api/expense-bills", Bill(vendor.Id, "G-2", 1000)))).IsInterState.Should().BeTrue();
    }

    [Fact]
    public async Task A_credit_note_cant_take_off_money_already_received_until_the_receipt_keeps_it_as_an_advance()
    {
        var w = await NewWorld();
        var c = w.Owner;
        var store = (await c.GetFromJsonAsync<List<StoreDto>>("/api/stores"))!.Single(s => s.IsDefault).Id;
        var item = await Ok<ProductDto>(await c.PostAsJsonAsync("/api/products", new UpsertProductRequest("CR-1", "Valve", null, 500m, 10, TaxRate: 18m)));
        var buyer = await Ok<CustomerDto>(await c.PostAsJsonAsync("/api/customers", new UpsertCustomerRequest("Paid-up buyer", null, "Pune", "India")));
        var inv = await Ok<SalesInvoiceDto>(await c.PostAsJsonAsync("/api/sales-invoices", new UpsertSalesInvoiceRequest(buyer.Id, null, null, null,
            store, null, null, [new SalesInvoiceLineRequest(null, item.Id, 2, 500m)])));
        inv = await Ok<SalesInvoiceDto>(await c.PostAsync($"/api/sales-invoices/{inv.Id}/submit", null));     // 2 × 500 + 18 % = 1,180
        var receipt = await Ok<MoneyDto>(await c.PostAsJsonAsync("/api/receipts", new RecordMoneyRequest(w.Account, null, buyer.Id, null, null,
            "NEFT", "R1", 1180m, null, [new(SettlementKind.SalesInvoice, inv.Id, 1180m, 0)])));
        async Task<SettlementDto> Settlement() => (await c.GetFromJsonAsync<SettlementDto>($"/api/receipts/settlement/sales-invoice/{inv.Id}"))!;

        // Fully received: a ₹118 credit (2 × ₹50 + 18 %) would leave the invoice owing −118 and the money nowhere.
        var note = await Ok<CreditNoteDto>(await c.PostAsJsonAsync("/api/credit-notes", new UpsertCreditNoteRequest(buyer.Id, "Rate Difference", null, null,
            "Price revised", null, [new CreditNoteLineRequest(inv.Lines.Single().Id!.Value, 2, 50m)])));
        (await Error(await c.PostAsync($"/api/credit-notes/{note.Id}/submit", null))).Should().Contain("Take at least 118.00 off");
        (await Settlement()).Outstanding.Should().Be(0);

        // The receipt keeps ₹118 back as an advance; then the note goes through and the invoice owes exactly nothing.
        await Ok<MoneyDto>(await c.PutAsJsonAsync($"/api/receipts/{receipt.Id}/allocations",
            new AllocateRequest([new(SettlementKind.SalesInvoice, inv.Id, 1062m, 0)])));
        await Ok<CreditNoteDto>(await c.PostAsync($"/api/credit-notes/{note.Id}/submit", null));
        (await Settlement()).Should().BeEquivalentTo(new { Total = 1180m, Noted = 118m, Settled = 1062m, Outstanding = 0m });
        // Re-saving the receipt's allocation as it is still works (it used to fail with "Only 0.00 … is still open").
        await Ok<MoneyDto>(await c.PutAsJsonAsync($"/api/receipts/{receipt.Id}/allocations",
            new AllocateRequest([new(SettlementKind.SalesInvoice, inv.Id, 1062m, 0)])));
    }
}
