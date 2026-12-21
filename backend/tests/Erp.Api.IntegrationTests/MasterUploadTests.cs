using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ClosedXML.Excel;
using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Services;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>Master › General › Excel Upload, with real workbooks.</summary>
[Collection(ApiCollection.Name)]
public class MasterUploadTests(ApiFactory factory)
{
    private const string Pw = "Passw0rd!", Url = "/api/master-upload";

    private static async Task<T> Ok<T>(HttpResponseMessage res)
    {
        res.IsSuccessStatusCode.Should().BeTrue(await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<T>())!;
    }
    private static async Task Refused(HttpResponseMessage res, string text, HttpStatusCode code = HttpStatusCode.BadRequest)
    {
        res.StatusCode.Should().Be(code);
        (await res.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).ToString().Should().Contain(text);
    }
    private static void Use(HttpClient c, AuthResponse a) => c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", a.AccessToken);
    private async Task<HttpClient> NewOrg()
    {
        var c = factory.CreateClient();
        Use(c, await Ok<AuthResponse>(await c.PostAsJsonAsync("/api/auth/register",
            new RegisterRequest("Org " + Guid.NewGuid().ToString("N")[..6], $"owner{Guid.NewGuid():N}@x.com", Pw, "Owner"))));
        return c;
    }
    private async Task<HttpClient> SignIn(string email, string password)
    {
        var c = factory.CreateClient();
        Use(c, await Ok<AuthResponse>(await c.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password))));
        return c;
    }

    private static string Bytes(XLWorkbook book)
    {
        using var s = new MemoryStream();
        book.SaveAs(s, new SaveOptions { EvaluateFormulasBeforeSaving = true });   // like Excel, which stores the results
        return Convert.ToBase64String(s.ToArray());
    }
    /// <summary>A workbook with these headers and rows, as somebody might make it without the template.</summary>
    private static string Book(string[] headers, params object?[][] rows)
    {
        using var book = new XLWorkbook();
        var sheet = book.AddWorksheet("Sheet1");
        for (var i = 0; i < headers.Length; i++) sheet.Cell(1, i + 1).SetValue(headers[i]);
        for (var r = 0; r < rows.Length; r++)
            for (var i = 0; i < rows[r].Length; i++)
                sheet.Cell(r + 2, i + 1).Value = XLCellValue.FromObject(rows[r][i]);
        return Bytes(book);
    }
    private static Task<HttpResponseMessage> Send(HttpClient c, string kind, string content, bool import = true, bool update = false) =>
        c.PostAsJsonAsync($"{Url}/{kind}", new MasterUploadRequest("file.xlsx", content, update, import));
    private static async Task<MasterUploadResultDto> Upload(HttpClient c, string kind, string content, bool import = true, bool update = false) =>
        await Ok<MasterUploadResultDto>(await Send(c, kind, content, import, update));
    private static async Task<XLWorkbook> Download(HttpClient c, string kind, bool data)
    {
        var f = (await c.GetFromJsonAsync<ExportFileDto>($"{Url}/{kind}/file?data={(data ? "true" : "false")}"))!;
        f.Base64.Should().BeTrue();
        f.FileName.Should().EndWith(".xlsx");
        return new XLWorkbook(new MemoryStream(Convert.FromBase64String(f.Content)));
    }
    private static async Task<List<ProductDto>> Items(HttpClient c) => (await c.GetFromJsonAsync<PagedResult<ProductDto>>("/api/products?pageSize=100"))!.Items.ToList();

    [Fact]
    public async Task The_template_of_every_master_can_be_filled_in_and_uploaded()
    {
        var c = await NewOrg();
        (await c.PostAsJsonAsync("/api/materials", new UpsertMaterialRequest("EN8", "Steel", null, null))).EnsureSuccessStatusCode();
        (await c.PostAsJsonAsync("/api/processes", new UpsertProcessRequest("TURN", "Turning", "In-house", 0, null))).EnsureSuccessStatusCode();
        (await c.PostAsJsonAsync("/api/uoms", new { Code = "NOS", Name = "Numbers", IsActive = true })).EnsureSuccessStatusCode();
        var kinds = (await c.GetFromJsonAsync<List<UploadKindDto>>(Url))!;
        kinds.Select(k => k.Key).Should().Equal("items", "customers", "vendors", "hsn-codes", "materials", "processes", "machines");
        foreach (var kind in kinds)
        {
            using var book = await Download(c, kind.Key, data: false);
            var sheet = book.Worksheet(1);
            var headers = sheet.Row(1).CellsUsed().Select(x => x.GetText()).ToList();
            headers.Select(h => h.TrimEnd(' ', '*')).Should().Equal(kind.Columns.Select(x => x.Header));
            // The example next to each column on the second sheet must itself be a good row.
            var help = book.Worksheet("How to fill");
            for (var i = 0; i < headers.Count; i++)
            {
                var example = help.Cell(i + 2, 4).GetText();
                if (kind.Key == "hsn-codes" && i == 0) example = "7318";   // the item's row added its own code
                if (kind.Key == "materials" && i == 0) example = "EN19";
                if (kind.Key == "processes" && i == 0) example = "MILL";
                sheet.Cell(2, i + 1).SetValue(example);
            }
            var r = await Upload(c, kind.Key, Bytes(book));
            r.Problems.Where(p => p.Severity == "Error").Should().BeEmpty(kind.Key);
            (r.Imported, r.Added, r.IgnoredColumns.Count).Should().Be((true, 1, 0), kind.Key);

            // Downloaded with data and sent back, nothing changes.
            using var full = await Download(c, kind.Key, data: true);
            var again = await Upload(c, kind.Key, Bytes(full), update: true);
            (again.Errors, again.Warnings, again.Changed, again.Added).Should().Be((0, 0, 0, 0), kind.Key);
            again.Same.Should().Be(again.Rows);
        }
        var item = (await Items(c)).Single();
        item.Should().BeEquivalentTo(new { Sku = "SHAFT-20", Uom = "NOS", Material = "EN8", HsnCode = "84831099", TaxRate = 18m, UnitPrice = 1250m, StockQuantity = 50, IsActive = true });
        (await c.GetFromJsonAsync<List<MachineDto>>("/api/machines"))!.Single().Should().BeEquivalentTo(new { Code = "CNC-01", Process = "TURN", InstalledOn = new DateOnly(2026, 12, 31) });
    }

    [Fact]
    public async Task A_check_saves_nothing_and_one_bad_row_keeps_the_whole_file_out()
    {
        var c = await NewOrg();
        var good = Book(["SKU", "Name", "Category"], ["A-1", "First", "Brand new"], ["A-2", "Second", "brand NEW"]);
        var check = await Upload(c, "items", good, import: false);
        (check.Imported, check.Added, check.Errors, check.Warnings).Should().Be((false, 2, 0, 1));
        (await Items(c)).Should().BeEmpty();
        (await c.GetFromJsonAsync<List<ItemCategoryDto>>("/api/item-categories"))!.Should().BeEmpty();

        var bad = await Upload(c, "items", Book(["SKU", "Name", "Sales price", "Unit", "Active", "Reorder level"],
            ["B-1", "Good", 10, null, null, null],
            ["B-2", null, "ten", "NOPE", "maybe", 1.5],
            ["b-1", "Twice", -1, null, null, null],
            [null, "No code", 1, null, null, null],
            ["B-3", "Too cheap", -1, null, null, null]));
        (bad.Imported, bad.Added, bad.Rows).Should().Be((false, 1, 5));
        bad.Problems.Select(p => (p.Row, p.Column, p.Message)).Should().Equal(
            (3, "Name", "Name is missing."), (3, "Unit", "Unit NOPE doesn't exist. Add it in Master › Units of Measure first."),
            (3, "Sales price", "ten isn't a number."), (3, "Reorder level", "1.5 isn't a whole number."), (3, "Active", "maybe isn't Yes or No."),
            (4, "SKU", "b-1 is in row 2 as well."), (5, "SKU", "SKU is missing."), (6, "Sales price", "Sales price must be between 0 and 10000000."));
        (await Items(c)).Should().BeEmpty();

        (await Upload(c, "items", good)).Imported.Should().BeTrue();
        (await Items(c)).Select(i => (i.Sku, i.Category)).Should().BeEquivalentTo([("A-1", "Brand new"), ("A-2", "Brand new")]);
    }

    [Fact]
    public async Task Existing_records_change_only_when_asked_and_only_in_the_filled_cells()
    {
        var c = await NewOrg();
        await Upload(c, "items", Book(["SKU", "Name", "HSN", "GST %", "Sales price", "Standard cost", "Opening stock"], ["P-1", "Pump", "8413", 18, 500, 300, 10], ["P-2", "Valve", "8413", 18, 50, null, null]));
        var file = Book(["sku", "unit price", "Name", "Stock", "My remark"], ["p-1", "₹ 1,25,000.50", null, 99, "x"], ["P-2", 50, null, null, null], ["P-3", 5, "Seal", null, null]);

        var skip = await Upload(c, "items", file);
        (skip.Added, skip.Skipped, skip.Changed).Should().Be((1, 2, 0));
        skip.IgnoredColumns.Should().Equal("My remark");
        (await Items(c)).Single(i => i.Sku == "P-1").UnitPrice.Should().Be(500);

        var update = await Upload(c, "items", file, update: true);
        (update.Added, update.Skipped, update.Changed, update.Same, update.Warnings).Should().Be((0, 0, 1, 2, 1));
        update.Preview.Single().Changes.Should().Equal("Sales price: 500 → 125000.5");
        update.Problems.Single().Message.Should().Contain("its stock stays 10");
        (await Items(c)).Single(i => i.Sku == "P-1").Should().BeEquivalentTo(new { Name = "Pump", UnitPrice = 125000.50m, StandardCost = 300m, TaxRate = 18m, StockQuantity = 10 });
    }

    [Fact]
    public async Task Opening_stock_goes_through_the_ledger_at_its_rate()
    {
        var c = await NewOrg();
        await Upload(c, "items", Book(["SKU", "Name", "Sales price", "Standard cost", "Opening stock", "Opening rate"],
            ["S-1", "Typed rate", 100, 70, 10, 65.5], ["S-2", "Cost", 100, 70, 10, null], ["S-3", "Price", 100, null, 10, null], ["S-4", "None", 100, 70, null, null]));
        var ledger = (await c.GetFromJsonAsync<PagedResult<StockLedgerRow>>("/api/stock/ledger?pageSize=100"))!.Items;
        ledger.Select(l => (l.Sku, l.QtyChange, l.Rate, l.ValueChange, l.VoucherType)).Should().BeEquivalentTo([
            ("S-1", 10, 65.5m, 655m, VoucherType.Opening), ("S-2", 10, 70m, 700m, VoucherType.Opening), ("S-3", 10, 100m, 1000m, VoucherType.Opening)]);
        // The balances behave like any other: what is there can be taken out on the item screen, no more.
        var item = (await Items(c)).Single(i => i.Sku == "S-1");
        item.StockQuantity.Should().Be(10);
        (await c.PutAsJsonAsync($"/api/products/{item.Id}", new UpsertProductRequest("S-1", "Typed rate", null, 100, 4, LoadedStockQuantity: 10))).EnsureSuccessStatusCode();
        (await Items(c)).Single(i => i.Sku == "S-1").StockQuantity.Should().Be(4);
    }

    [Fact]
    public async Task Item_codes_follow_the_masters()
    {
        var c = await NewOrg();
        await Upload(c, "hsn-codes", Book(["Code", "GST %", "Active"], ["7308", 12, "Yes"], ["8483", 18, "No"]));
        var r = await Upload(c, "items", Book(["SKU", "Name", "HSN / SAC", "GST %"], ["H-1", "From the code", 7308, null], ["H-2", "Typed", "7308", 5], ["H-3", "New code", "998898", 18]));
        r.Problems.Single().Message.Should().Contain("998898 is a new code");
        (await Items(c)).Select(i => (i.Sku, i.HsnCode, i.TaxRate)).Should().BeEquivalentTo([("H-1", "7308", 12m), ("H-2", "7308", 5m), ("H-3", "998898", 18m)]);
        (await c.GetFromJsonAsync<List<HsnCodeDto>>("/api/hsn-codes"))!.Single(h => h.Code == "998898").Should().BeEquivalentTo(new { Kind = "SAC", TaxRate = 18m, IsActive = true });
        var bad = await Upload(c, "items", Book(["SKU", "Name", "HSN / SAC"], ["H-4", "Inactive", "8483"], ["H-5", "Short", "84"]));
        bad.Problems.Select(p => p.Message).Should().Equal("HSN / SAC code 8483 is inactive.", "The HSN / SAC code must be 4 to 8 digits.");
    }

    [Fact]
    public async Task Customers_are_found_by_name_and_their_state_and_gstin_are_checked()
    {
        var c = await NewOrg();
        string[] headers = ["Customer Name", "GSTIN", "State", "Country", "Phone", "Payment terms"];
        var r = await Upload(c, "customers", Book(headers,
            ["Sharma Industries", "27aapfu0939f1zv", "MH", null, 9000090000, 30],
            ["Wrong state", "27AAPFU0939F1ZV", "Karnataka", null, null, null],
            ["Georgia Tools", "US-99", "GA", "USA", null, null]));
        r.Imported.Should().BeTrue();
        r.Problems.Select(p => (p.Row, p.Message)).Should().Equal((3, "The GSTIN 27AAPFU0939F1ZV isn't from Karnataka."), (3, "Sharma Industries has the GSTIN 27AAPFU0939F1ZV as well."));
        var all = (await c.GetFromJsonAsync<PagedResult<CustomerDto>>("/api/customers"))!.Items;
        all.Single(x => x.Name == "Sharma Industries").Should().BeEquivalentTo(new { TaxId = "27AAPFU0939F1ZV", State = "Maharashtra", Country = "India", Phone = "9000090000", PaymentTermsDays = 30 });
        all.Single(x => x.Name == "Georgia Tools").State.Should().Be("GA");

        (await Upload(c, "customers", Book(headers, ["Typo", null, "Maharastra", null, null, null]))).Problems.Single().Message.Should().Contain("isn't a state of India");
        // Two with the same name can't be told apart.
        (await c.PostAsJsonAsync("/api/customers", new UpsertCustomerRequest("SHARMA industries", null, null, null))).EnsureSuccessStatusCode();
        (await Upload(c, "customers", Book(headers, ["sharma industries", null, null, null, "1", null]), update: true)).Problems.Single().Message.Should().Contain("2 records are called");
        (await Upload(c, "customers", Book(headers, ["Sharma Industries", null, null, null, "1", null]), update: true)).Changed.Should().Be(1);
    }

    [Fact]
    public async Task What_Excel_does_to_numbers_is_noticed()
    {
        var c = await NewOrg();
        using var book = new XLWorkbook();
        var s = book.AddWorksheet("HSN SAC Codes");
        s.Cell(1, 1).SetValue("Our codes, 2026");   // a title above the headers
        (s.Cell(3, 1).Value, s.Cell(3, 2).Value) = ("Code *", "GST %");
        s.Cell(4, 1).Value = 401; s.Cell(4, 1).Style.NumberFormat.Format = "0000";
        s.Cell(4, 2).Value = 0.05; s.Cell(4, 2).Style.NumberFormat.Format = "0%";
        s.Cell(5, 1).SetValue("7318"); s.Cell(5, 2).FormulaA1 = "9+9";
        book.AddWorksheet("Other").Cell(1, 1).SetValue("ignored");
        var r = await Upload(c, "hsn-codes", Bytes(book));
        (r.Sheet, r.Imported, r.Added).Should().Be(("HSN SAC Codes", true, 2));
        (await c.GetFromJsonAsync<List<HsnCodeDto>>("/api/hsn-codes"))!.Select(h => (h.Code, h.TaxRate)).Should().Equal(("0401", 5m), ("7318", 18m));

        var bad = await Upload(c, "vendors", Book(["Name", "Account number", "Phone", "Notes"],
            ["Rounded", 1234567890123456d, "9.00009E+9", new DateTime(2026, 2, 1)]));
        bad.Problems.Select(p => p.Message.Split('.')[0]).Should().Equal("9", "Excel keeps only 15 digits of a number", "Excel turned this into a date");

        using var raw = new XLWorkbook();
        raw.AddWorksheet("x").Cell(1, 1).SetValue("Name");
        raw.Worksheet(1).Cell(2, 1).FormulaA1 = "UPPER(\"a\")";
        using var m = new MemoryStream();
        raw.SaveAs(m);
        (await Upload(c, "vendors", Convert.ToBase64String(m.ToArray()))).Problems.Single().Message.Should().Contain("no stored result");
    }

    [Fact]
    public async Task Files_that_are_not_workbooks_are_refused()
    {
        var c = await NewOrg();
        static string B(params byte[] b) => Convert.ToBase64String(b);
        await Refused(await Send(c, "items", "***"), "in one piece");
        await Refused(await Send(c, "items", B(1, 2, 3)), "Excel workbook");
        await Refused(await Send(c, "items", B(0xD0, 0xCF, 0x11, 0xE0)), "password");
        await Refused(await Send(c, "items", B(new byte[UploadWorkbook.MaxFileBytes + 1])), "larger than 3 MB");
        await Refused(await Send(c, "items", Book(["Nothing", "we", "know"], ["a", "b", "c"])), "has no column");
        await Refused(await Send(c, "items", Book(["SKU", "Name"])), "no rows below");
        await Refused(await Send(c, "items", Book(["SKU", "Name", "Item Name"], ["a", "b", "c"])), "two columns");
        using (var items = await Download(c, "items", data: false))   // its columns would do for a material
            await Refused(await Send(c, "materials", Bytes(items)), "This is the sheet for Items");
        await Refused(await Send(c, "nothing", Book(["SKU"], ["a"])), "no such upload", HttpStatusCode.NotFound);

        // A small file that unpacks to 60 MB.
        using var s = new MemoryStream();
        using (var zip = new ZipArchive(s, ZipArchiveMode.Create, leaveOpen: true))
        using (var e = zip.CreateEntry("xl/worksheets/sheet1.xml").Open())
            for (var i = 0; i < 60; i++) e.Write(new byte[1024 * 1024]);
        await Refused(await Send(c, "items", B(s.ToArray())), "too large when unpacked");
    }

    [Fact]
    public async Task The_rights_on_the_masters_own_page_count()
    {
        var file = Book(["Name"], ["Rights " + Guid.NewGuid().ToString("N")[..8]]);
        var staff = await SignIn("staff@demo.com", "Staff@1234");   // may edit customers, but has no right to uploads
        (await staff.GetAsync(Url)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Send(staff, "customers", file)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await factory.CreateClient().GetAsync(Url)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // An upload right alone opens nothing: give it to a User of a new organization.
        var owner = await NewOrg();
        var mail = $"u{Guid.NewGuid():N}@x.com";
        (await owner.PostAsJsonAsync("/api/users", new CreateUserRequest(mail, "U", Pw, "User"))).EnsureSuccessStatusCode();
        var id = (await owner.GetFromJsonAsync<List<System.Text.Json.JsonElement>>("/api/users"))!.Single(u => u.GetProperty("email").GetString() == mail).GetProperty("id").GetGuid();
        (await owner.PutAsJsonAsync($"/api/master/users/{id}/rights",
            new SetRightsRequest([new SetRightsItem(79, false, new PageRightsDto(true, false, true, true, false, false))]))).EnsureSuccessStatusCode();
        var user = await SignIn(mail, Pw);
        (await user.GetFromJsonAsync<List<UploadKindDto>>(Url))!.Select(k => k.Key).Should().Equal("customers");
        (await Send(user, "items", Book(["SKU", "Name"], ["X", "X"]))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await user.GetAsync($"{Url}/vendors/file?data=true")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Upload(user, "customers", file)).Added.Should().Be(1);

        // And another organization has its own records.
        (await Upload(await NewOrg(), "customers", file)).Added.Should().Be(1);
    }

    [Fact]
    public async Task Two_imports_at_once_do_not_make_doubles()
    {
        var c = await NewOrg();
        var file = Book(["Name"], Enumerable.Range(1, 50).Select(i => new object?[] { $"Party {i}" }).ToArray());
        var both = await Task.WhenAll(Upload(c, "customers", file), Upload(c, "customers", file));
        both.Sum(r => r.Added).Should().Be(50);
        both.Sum(r => r.Skipped).Should().Be(50);
    }

    [Fact]
    public async Task A_full_file_fits_and_is_quick()
    {
        var c = await NewOrg();
        var file = Book(["SKU", "Name", "Category", "HSN", "GST %", "Sales price", "Opening stock"],
            Enumerable.Range(1, UploadWorkbook.MaxRows).Select(i => new object?[] { $"BULK-{i}", $"Item {i}", $"Cat {i % 20}", "7318", 18, i, 2 }).ToArray());
        var clock = System.Diagnostics.Stopwatch.StartNew();
        (await Upload(c, "items", file)).Added.Should().Be(UploadWorkbook.MaxRows);
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30));
        (await c.GetFromJsonAsync<PagedResult<ProductDto>>("/api/products"))!.Total.Should().Be(UploadWorkbook.MaxRows);
        await Refused(await Send(c, "items", Book(["SKU"], Enumerable.Range(1, UploadWorkbook.MaxRows + 1).Select(i => new object?[] { $"Z{i}" }).ToArray())), "more than 5,000 rows");
    }
}
