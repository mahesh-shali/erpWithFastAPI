using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Erp.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Data;

/// <summary>
/// Dummy data to try GSTR-1 and Tally Upload with (dev only, part of <c>--seed</c>): an organization of its own on Pro Max, so
/// Demo Corp keeps its plan and its figures. Last month has a document for every table of GSTR-1 plus purchases for Tally; this
/// month has an invoice with mistakes, to see the checks. Made with the real services, so numbers, stock and GST are right.
/// Everything is dated the 1st or 2nd: Tally without a licence (Educational mode) only takes those days and the 31st.
/// All names and GSTINs are invented; the GSTINs only have a valid check digit.
/// </summary>
public static class GstDemoData
{
    public static readonly Guid OrgId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    public const string Email = "gst@demo.com";
    public const string Password = "Gst@12345";

    public static async Task SeedAsync(DbContextOptions<ErpDbContext> options, IPasswordHasher hasher, TimeProvider clock, ILogger log, CancellationToken ct)
    {
        var userId = Guid.NewGuid();
        var tenant = new FixedTenantContext(OrgId, userId);
        await using var db = new ErpDbContext(options, tenant);
        if (await db.Organizations.AnyAsync(o => o.Id == OrgId, ct) || await db.Users.IgnoreQueryFilters().AnyAsync(u => u.Email == Email, ct)) return;

        var today = clock.BusinessDate();
        var thisMonth = new DateOnly(today.Year, today.Month, 1);
        var first = thisMonth.AddMonths(-1);
        var second = first.AddDays(1);
        var now = clock.GetUtcNow().UtcDateTime;

        db.Organizations.Add(new Organization
        {
            Id = OrgId, Name = "GST Demo Valves Pvt Ltd", TaxId = "27AAACD0000A1ZV", Address = "Plot 12, MIDC Bhosari", City = "Pune", State = "Maharashtra",
            PostalCode = "411026", Phone = "020 5550 0100", Email = "accounts@gstdemo.example",
        });
        db.Users.Add(new User
        {
            Id = userId, OrganizationId = OrgId, Email = Email, PasswordHash = hasher.Hash(Password), FullName = "GST Demo Owner", RoleId = Roles.SuperAdminId,
        });
        db.PlanPayments.Add(new PlanPayment
        {
            Plan = PlanCode.ProMax, Amount = 2499, TaxAmount = 449.82m, Total = 2948.82m, PeriodDays = 365, Status = PlanPaymentStatus.Paid, Provider = "Demo data",
            CreatedByUserId = userId, CreatedAt = now, PaidAt = now, PeriodStart = now, PeriodEnd = now.AddDays(365),
        });
        var nos = new Uom { Id = Guid.NewGuid(), Code = "NOS", Name = "Numbers" };
        var kgs = new Uom { Id = Guid.NewGuid(), Code = "KGS", Name = "Kilograms" };
        db.Uoms.AddRange(nos, kgs);
        db.Currencies.Add(new Currency { Id = Guid.NewGuid(), Code = "USD", Name = "US Dollar", Symbol = "$", IsActive = true });

        Product Item(string sku, string name, string? hsn, decimal tax, decimal price, Uom uom, string type = ItemType.FinishedGood)
        {
            var p = new Product { Id = Guid.NewGuid(), Sku = sku, Name = name, HsnCode = hsn, TaxRate = tax, UnitPrice = price, UomId = uom.Id, ItemType = type };
            db.Products.Add(p);
            return p;
        }
        var valve = Item("BV-25", "Ball valve 25 mm", "84818030", 18, 1250, nos);
        var nozzle = Item("SN-10", "Sprinkler nozzle", "84242000", 5, 180, nos);
        var manual = Item("MB-01", "Printed maintenance manual", "49011010", 0, 150, nos);
        var noHsn = Item("GK-05", "Gasket kit", null, 18, 90, nos);
        var steel = Item("SS-304", "Stainless steel bar 304", "72221111", 18, 240, kgs, ItemType.RawMaterial);

        Customer Buyer(string name, string? gstin, string? city, string? state, string? pin, string country = "India")
        {
            var c = new Customer
            {
                Id = Guid.NewGuid(), Name = name, TaxId = gstin, Address = "1 Industrial Estate", City = city, State = state, PostalCode = pin, Country = country,
                PaymentTermsDays = 30,
            };
            db.Customers.Add(c);
            return c;
        }
        var pune = Buyer("Pune Pumps Pvt Ltd", "27AAACP1111B1ZB", "Pune", "Maharashtra", "411001");
        var bengaluru = Buyer("Karnataka Irrigation Ltd", "29AAACK2222C1Z4", "Bengaluru", "Karnataka", "560001");
        var walkIn = Buyer("Walk-in customer", null, "Pune", "Maharashtra", "411002");
        var farm = Buyer("Anand Farms", null, "Surat", "Gujarat", "395001");
        var houston = Buyer("Houston Flow Inc", null, "Houston", "Texas", "77001", "United States");
        var wrong = Buyer("Typing Mistake Traders", "27AAACP1111B1Z", "Nashik", "Maharashtra", "422001");
        var mill = new Vendor
        {
            Id = Guid.NewGuid(), Name = "Chennai Steel Mills", TaxId = "33AAACT3333D1ZY", Address = "44 Harbour Road", City = "Chennai", State = "Tamil Nadu",
            PostalCode = "600001", Country = "India", PaymentTermsDays = 45,
        };
        db.Vendors.Add(mill);
        await db.SaveChangesAsync(ct);

        var posting = new StockPosting(db, tenant, clock);
        var store = await posting.EnsureDefaultStoreAsync(ct);
        var stock = new InventoryService(db, posting, tenant, clock);
        var invoices = new SalesInvoiceService(db, posting, tenant, clock, new PrintTemplateService(db, tenant));
        var credits = new CreditNoteService(db, posting, tenant, clock);

        var opening = await stock.CreateEntryAsync(new UpsertStockEntryRequest("Receipt", first, null, store, "Opening stock",
            [new(valve.Id, 1000, 700), new(nozzle.Id, 1000, 100), new(manual.Id, 100, 60), new(noHsn.Id, 100, 50)]), ct);
        await stock.SubmitEntryAsync(opening.Id, ct);

        async Task<SalesInvoiceDto> Sell(Customer c, DateOnly date, ExportDetailsRequest? export, params (Product Item, int Qty, decimal Rate)[] lines)
        {
            var d = await invoices.CreateAsync(new UpsertSalesInvoiceRequest(c.Id, null, date, null, store, null, null,
                lines.Select(l => new SalesInvoiceLineRequest(null, l.Item.Id, l.Qty, export is null ? l.Rate : 0, ForeignRate: export is null ? null : l.Rate)).ToList(),
                Export: export), ct);
            return await invoices.SubmitAsync(d.Id, ct);
        }
        var registered = await Sell(pune, first, null, (valve, 40, 1250), (nozzle, 100, 180));           // 4A, CGST + SGST, two rates
        await Sell(bengaluru, first, null, (valve, 60, 1225.50m));                                       // 4A, IGST
        var counter = await Sell(walkIn, first, null, (valve, 2, 1400), (nozzle, 5, 200));               // 7, own state
        var large = await Sell(farm, first, null, (valve, 100, 1300));                                   // 5: other state, above ₹1 lakh
        await Sell(farm, second, null, (nozzle, 50, 190));                                               // 7, other state
        await Sell(houston, second, new ExportDetailsRequest("USD", 84.25m, ExportTaxMode.Lut, "INNSA1", "Houston", "United States", "1234567", second), (valve, 50, 18.5m));
        await Sell(houston, second, new ExportDetailsRequest("USD", 84.25m, ExportTaxMode.Igst, "INNSA1", "Houston", "United States"), (nozzle, 200, 2.75m)); // no shipping bill yet
        await Sell(walkIn, second, null, (manual, 10, 150));                                             // 8: nil rated
        var mistake = await Sell(pune, second, null, (valve, 1, 1250));
        await invoices.CancelAsync(mistake.Id, ct);                                                      // only in table 13

        async Task Credit(SalesInvoiceDto inv, string kind, string reason, int qty, decimal rate)
        {
            var n = await credits.CreateAsync(new UpsertCreditNoteRequest(inv.CustomerId, kind, second, null, reason, null,
                [new(inv.Lines[0].Id!.Value, qty, rate)]), ct);
            await credits.SubmitAsync(n.Id, ct);
        }
        await Credit(registered, CreditNoteKind.SalesReturn, "Damaged in transit", 4, 1250);             // 9B, registered
        await Credit(large, CreditNoteKind.RateDifference, "Price agreed later", 100, 50);               // 9B, unregistered
        await Credit(counter, CreditNoteKind.SalesReturn, "Wrong size", 1, 1400);                        // deducted in 7

        // Labour work for a registered customer: a service (SAC), in 4A.
        var orders = new LabourWorkOrderService(db, posting, tenant, clock);
        var order = await orders.CreateAsync(new UpsertLabourWorkOrderRequest(pune.Id, first, "PP/DC/88", first, null, store, null,
            [new(steel.Id, "Turning and threading", 200, 35, 18, "998898")]), ct);
        order = await orders.SubmitAsync(order.Id, ct);
        var challans = new LabourChallanService(db, posting, tenant, clock);
        var challan = await challans.CreateAsync(new UpsertLabourChallanRequest(order.Id, second, "MH12AB1234", null, [new(order.Lines[0].Id, 200)]), ct);
        challan = await challans.SubmitAsync(challan.Id, ct);
        var labour = new LabourInvoiceService(db, posting, tenant, clock);
        var bill = await labour.CreateAsync(new UpsertLabourInvoiceRequest(challan.Id, second, null, null, [new(challan.Lines[0].Id, 200, 35, 18)]), ct);
        await labour.SubmitAsync(bill.Id, ct);

        // Purchase → GRN → inspection → stock → vendor's bill, and a debit note for what was rejected (Tally only).
        var purchases = new PurchaseOrderService(db, posting, tenant, clock);
        var po = await purchases.CreateAsync(new UpsertPurchaseOrderRequest(mill.Id, "Purchase", first, null, null, null, null, null, 1500, 0, 0, 0,
            [new(steel.Id, 500, 240)]), ct);
        await new ApprovalService(db, tenant, clock).ApproveAsync(ApprovalService.PurchaseOrderType, po.Id, ct);
        var receipts = new GoodsReceiptService(db, posting, tenant, clock);
        var grn = await receipts.CreateAsync(new UpsertGoodsReceiptRequest(po.Id, first, "CSM/1042", first, null, null, [new(po.Lines[0].Id, 500)]), ct);
        await receipts.SubmitAsync(grn.Id, ct);
        await receipts.RecordInspectionAsync(grn.Id, new RecordInspectionRequest(null, [new(grn.Lines[0].Id, 480, 20, "Surface cracks")]), ct);
        var intoStock = new StoreCreditNoteService(db, posting, tenant, clock);
        var scn = await intoStock.CreateAsync(new UpsertStoreCreditNoteRequest(grn.Id, store, second, null, [new(grn.Lines[0].Id, 480)]), ct);
        await intoStock.SubmitAsync(scn.Id, ct);
        var vendorBills = new PurchaseBillService(db, posting, tenant, clock);
        var vendorBill = await vendorBills.CreateAsync(new UpsertPurchaseBillRequest(mill.Id, second, "CSM/1042", first, null, null, 1500, 0, 0, 0,
            [new(grn.Lines[0].Id, 480, 240, 0, 18)]), ct);
        await vendorBills.SubmitAsync(vendorBill.Id, ct);
        var debits = new DebitNoteService(db, posting, tenant, clock);
        var debit = await debits.CreateAsync(new UpsertDebitNoteRequest(mill.Id, DebitNoteKind.RateDifference, second, "Rate higher than agreed", null,
            [new((await db.PurchaseBillLines.AsNoTracking().FirstAsync(l => l.PurchaseBillId == vendorBill.Id, ct)).Id, 480, 5)]), ct);
        await debits.SubmitAsync(debit.Id, ct);

        // This month: what the checks are for. No HSN code, and a GSTIN one character short.
        await Sell(wrong, thisMonth, null, (noHsn, 10, 90));
        await Sell(pune, thisMonth, null, (valve, 5, 1250));

        log.LogInformation("Seeded GST demo data for {Month}: sign in as {Email}", first.ToString("yyyy-MM"), Email);
    }
}
