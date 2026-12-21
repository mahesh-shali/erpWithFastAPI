using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>Profit and loss and balance sheet: figures worked out by hand, through purchase, subcontract and dispatch, over the turn of a year.</summary>
[Collection(ApiCollection.Name)]
public class FinancialStatementTests(ApiFactory factory)
{
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddMinutes(330));
    private static DateOnly YearStart(DateOnly d) => new(FinancialYear.StartYear(d), 4, 1);

    private static async Task<T> Ok<T>(HttpResponseMessage res)
    {
        res.IsSuccessStatusCode.Should().BeTrue(await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<T>())!;
    }
    private static async Task<T> Post<T>(HttpClient c, string url, object? body = null) => await Ok<T>(await c.PostAsJsonAsync(url, body));
    private async Task<HttpClient> SignIn(string email, string password)
    {
        var c = factory.CreateClient();
        var auth = await Post<AuthResponse>(c, "/api/auth/login", new LoginRequest(email, password));
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return c;
    }
    private static string ProfitUrl(DateOnly from, DateOnly to) => $"/api/financial-statements/profit-and-loss?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}";
    private static async Task<ProfitAndLossDto> Profit(HttpClient c, DateOnly from, DateOnly to) => await Ok<ProfitAndLossDto>(await c.GetAsync(ProfitUrl(from, to)));
    private static async Task<BalanceSheetDto> Sheet(HttpClient c, DateOnly date)
    {
        var b = await Ok<BalanceSheetDto>(await c.GetAsync($"/api/financial-statements/balance-sheet?date={date:yyyy-MM-dd}"));
        b.TotalAssets.Should().Be(b.TotalLiabilities);
        b.Assets.Sum(g => g.Lines.Sum(l => l.Amount)).Should().Be(b.TotalAssets);
        return b;
    }
    private static Dictionary<string, decimal> Amounts(IEnumerable<StatementGroupDto> groups) => groups.ToDictionary(g => g.Name, g => g.Amount);

    [Fact]
    public async Task Demo_company()
    {
        var c = await SignIn(GstDemoData.Email, GstDemoData.Password);
        var p = await Profit(c, YearStart(Today), Today);
        Amounts(p.Income).Should().Equal(new Dictionary<string, decimal> { ["Sales Accounts"] = 413_349.50m });
        // Opening stock put in: 1000 valves at 700, 1000 nozzles at 100, 100 manuals at 60, 100 gaskets at 50. Left: 748, 645, 90, 90 and 480 kg of steel at 240.
        Amounts(p.Costs).Should().Equal(new Dictionary<string, decimal>
        {
            ["Stock put in without a purchase"] = 811_000, ["Purchase Accounts"] = 112_800, ["Direct Expenses"] = 1_500, ["Less: closing stock"] = -713_200,
        });
        p.GrossProfit.Should().Be(201_249.50m);
        Amounts(p.OtherIncome).Should().Equal(new Dictionary<string, decimal> { ["Indirect Incomes"] = 450 });
        p.NetProfit.Should().Be(147_163.70m);

        var b = await Sheet(c, Today);
        b.Liabilities.Single(g => g.Name == "Profit & Loss A/c").Lines.Should().ContainSingle(l => l.Name == "This financial year" && l.Amount == p.NetProfit);
        b.Liabilities.Single(g => g.Name == "Capital Account").Amount.Should().Be(260_000 + 811_000);
        Amounts(b.Assets).Should().Contain("Closing stock", 713_200).And.Contain("Bank Accounts", 274_579).And.Contain("Cash-in-Hand", 23_150);
        // The same stock as on the inventory screen.
        var details = (await c.GetFromJsonAsync<PagedResult<StockDetailsRow>>("/api/stock/details?pageSize=100"))!;
        details.Items.Sum(r => r.StockValue).Should().Be(713_200);
    }

    [Fact]
    public async Task Stock_on_its_way_is_no_profit_and_the_year_turns()
    {
        var c = factory.CreateClient();
        var auth = await Post<AuthResponse>(c, "/api/auth/register", new RegisterRequest("Org " + Guid.NewGuid().ToString("N")[..6], $"owner{Guid.NewGuid():N}@x.com", "Passw0rd!", "Owner"));
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        var start = YearStart(Today);
        var last = start.AddDays(-20);
        (await Sheet(c, Today)).Assets.Should().BeEmpty();

        var store = (await c.GetFromJsonAsync<List<StoreDto>>("/api/stores"))!.Single(s => s.IsDefault).Id;
        async Task<Guid> Item(string sku) => (await Post<ProductDto>(c, "/api/products", new UpsertProductRequest(sku, "Item " + sku, null, 100, 0, TaxRate: 18))).Id;
        Guid a = await Item("A"), raw = await Item("R"), plated = await Item("P");
        var buyer = (await Post<CustomerDto>(c, "/api/customers", new UpsertCustomerRequest("Acme", null, null, null))).Id;
        var vendor = (await Post<VendorDto>(c, "/api/vendors", new UpsertVendorRequest("Shine Platers"))).Id;
        async Task<SalesInvoiceDto> Sell(int qty, DateOnly date)
        {
            var i = await Post<SalesInvoiceDto>(c, "/api/sales-invoices", new UpsertSalesInvoiceRequest(buyer, null, date, null, store, null, null, [new SalesInvoiceLineRequest(null, a, qty, 200)]));
            return await Post<SalesInvoiceDto>(c, $"/api/sales-invoices/{i.Id}/submit");
        }

        // Last year: 20 × A at 50 and 100 × R at 20 put in; 4 × A sold for 200 each.
        var entry = await Post<StockEntryDto>(c, "/api/stock-entries", new UpsertStockEntryRequest("Receipt", last, null, store, null, [new(a, 20, 50), new(raw, 100, 20)]));
        await Post<StockEntryDto>(c, $"/api/stock-entries/{entry.Id}/submit");
        await Sell(4, last);
        var old = await Profit(c, YearStart(last), start.AddDays(-1));
        old.GrossProfit.Should().Be(4 * (200 - 50));
        old.Notes.Should().ContainSingle(n => n.StartsWith("Opening stock"));
        var sheet = await Sheet(c, last);
        Amounts(sheet.Assets).Should().Equal(new Dictionary<string, decimal> { ["Closing stock"] = 2_800, ["Sundry Debtors"] = 944 });
        Amounts(sheet.Liabilities).Should().Equal(new Dictionary<string, decimal> { ["Capital Account"] = 3_000, ["Profit & Loss A/c"] = 600, ["Duties & Taxes"] = 144 });
        (await Sheet(c, last.AddDays(-1))).TotalAssets.Should().Be(0);

        async Task<(decimal Profit, Dictionary<string, decimal> Stock, decimal Owed)> Now()
        {
            var p = await Profit(c, start, Today);
            var b = await Sheet(c, Today);
            b.Liabilities.Single(g => g.Name == "Profit & Loss A/c").Lines.Single(l => l.Name == "Earlier financial years").Amount.Should().Be(600);
            b.Liabilities.Single(g => g.Name == "Profit & Loss A/c").Amount.Should().Be(600 + p.NetProfit);
            return (p.NetProfit, b.Assets.Single(g => g.Name == "Closing stock").Lines.ToDictionary(l => l.Name, l => l.Amount),
                b.Liabilities.SelectMany(g => g.Lines).Where(l => l.Name == "Goods received, not billed yet").Sum(l => l.Amount));
        }
        const string inStores = "In the stores", dispatched = "Sent on delivery challans, not invoiced", processing = "Material at subcontractors", notStored = "Billed, not in a store yet";

        // Material worth 400 goes out for 10 processed items at 30 each: still ours.
        var po = await Post<PurchaseOrderDto>(c, "/api/purchase-orders", new UpsertPurchaseOrderRequest(vendor, "Subcontract", null, null, null, null, null, null, 0, 0, 0, 0, [new(plated, 10, 30)]));
        await Post<ApprovalResultDto>(c, $"/api/approvals/purchase-order/{po.Id}/approve");
        var sc = await Post<SubcontractChallanDto>(c, "/api/subcontract-challans", new UpsertSubcontractChallanRequest(po.Id, store, null, null, null, [new(po.Lines[0].Id, raw, 20, null)]));
        await Post<SubcontractChallanDto>(c, $"/api/subcontract-challans/{sc.Id}/submit");
        var now = await Now();
        now.Profit.Should().Be(0);
        now.Stock.Should().Equal(new Dictionary<string, decimal> { [inStores] = 2_400, [processing] = 400 });

        // 5 come back, 1 spoilt (its material, 40, is lost); 3 go into the store at 30 + 40 and are owed for.
        var grn = await Post<GoodsReceiptDto>(c, "/api/goods-receipts", new UpsertGoodsReceiptRequest(po.Id, null, "DC-9", Today, null, null, [new(po.Lines[0].Id, 5)]));
        await Post<GoodsReceiptDto>(c, $"/api/goods-receipts/{grn.Id}/submit");
        var line = (await c.GetFromJsonAsync<GoodsReceiptDto>($"/api/goods-receipts/{grn.Id}"))!.Lines[0].Id;
        (await c.PutAsJsonAsync($"/api/incoming-inspections/{grn.Id}", new RecordInspectionRequest(null, [new(line, 4, 1, "Spoilt")]))).EnsureSuccessStatusCode();
        async Task Store(int qty)
        {
            var scn = await Post<StoreCreditNoteDto>(c, "/api/store-credit-notes", new UpsertStoreCreditNoteRequest(grn.Id, store, null, null, [new(line, qty)]));
            await Post<StoreCreditNoteDto>(c, $"/api/store-credit-notes/{scn.Id}/submit");
        }
        await Store(3);
        now = await Now();
        now.Should().BeEquivalentTo((Profit: -40m, Stock: new Dictionary<string, decimal> { [inStores] = 2_610, [processing] = 240 }, Owed: 90m));

        // The vendor bills all 4: now one is billed and not in a store. Then it is.
        var bill = await Post<PurchaseBillDto>(c, "/api/purchase-bills", new UpsertPurchaseBillRequest(vendor, null, "B-1", Today, null, null, 0, 0, 0, 0, [new(line, 4, 30, 0, 0)]));
        await Post<PurchaseBillDto>(c, $"/api/purchase-bills/{bill.Id}/submit");
        now = await Now();
        now.Should().BeEquivalentTo((Profit: -40m, Stock: new Dictionary<string, decimal> { [inStores] = 2_610, [processing] = 240, [notStored] = 30 }, Owed: 0m));
        await Store(1);
        now = await Now();
        now.Should().BeEquivalentTo((Profit: -40m, Stock: new Dictionary<string, decimal> { [inStores] = 2_680, [processing] = 200 }, Owed: 0m));

        // 5 × A leave on a challan, 2 of them are invoiced: profit on those two only. A cancelled invoice leaves no trace.
        var order = await Post<CustomerPoDto>(c, "/api/customer-pos", new UpsertCustomerPoRequest(buyer, "PO-1", null, null, null, [new(a, 6, 200)]));
        await Post<ApprovalResultDto>(c, $"/api/approvals/customer-po/{order.Id}/approve");
        var dc = await Post<DeliveryChallanDto>(c, "/api/delivery-challans", new UpsertDeliveryChallanRequest(order.Id, store, null, null, null, null, null, [new(order.Lines[0].Id, 5)]));
        dc = await Post<DeliveryChallanDto>(c, $"/api/delivery-challans/{dc.Id}/submit");
        (await Now()).Profit.Should().Be(-40);
        var inv = await Post<SalesInvoiceDto>(c, "/api/sales-invoices", new UpsertSalesInvoiceRequest(null, null, null, null, Guid.Empty, null, null,
            [new SalesInvoiceLineRequest(null, null, 2, 200, DeliveryChallanLineId: dc.Lines[0].Id)], dc.Id));
        await Post<SalesInvoiceDto>(c, $"/api/sales-invoices/{inv.Id}/submit");
        var gone = await Sell(1, last);
        await Post<SalesInvoiceDto>(c, $"/api/sales-invoices/{gone.Id}/cancel");
        now = await Now();
        now.Should().BeEquivalentTo((Profit: 260m, Stock: new Dictionary<string, decimal> { [inStores] = 2_430, [dispatched] = 150, [processing] = 200 }, Owed: 0m));
        Amounts((await Sheet(c, Today)).Liabilities).Should().Equal(new Dictionary<string, decimal>
        {
            ["Capital Account"] = 3_000, ["Profit & Loss A/c"] = 860, ["Sundry Creditors"] = 120, ["Duties & Taxes"] = 216,
        });

        // A Sales Order sends stock out without booking a sale: said so.
        (await Profit(c, start, Today)).Notes.Should().BeEmpty();
        await Post<object>(c, "/api/orders", new CreateOrderRequest(buyer, [new(a, 1)]));
        var after = await Profit(c, start, Today);
        after.NetProfit.Should().Be(210);
        after.Notes.Should().ContainSingle().Which.Should().Contain("₹50.00");

        (await c.GetAsync(ProfitUrl(last, start))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Rights()
    {
        string[] urls = [ProfitUrl(Today, Today), $"/api/financial-statements/balance-sheet?date={Today:yyyy-MM-dd}"];
        foreach (var (email, password, status) in new[]
        {
            ("admin@demo.com", "Admin@123", HttpStatusCode.OK), ("lead@demo.com", "Lead@12345", HttpStatusCode.OK), ("staff@demo.com", "Staff@1234", HttpStatusCode.Forbidden),
        })
        {
            var c = await SignIn(email, password);
            foreach (var url in urls) (await c.GetAsync(url)).StatusCode.Should().Be(status);
        }
        foreach (var url in urls) (await factory.CreateClient().GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
