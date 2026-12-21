using Erp.Api.Contracts;
using Erp.Api.Controllers;
using Erp.Api.Data;
using Erp.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

// The masters of Master › General › Excel Upload. A new one needs a class here and a place in MasterSheet.All().

internal sealed class ItemSheet() : MasterSheet<Product, UpsertProductRequest>("items", "Items", PageKeys.Products, "/master/items",
    new("Sku", "SKU", true, "The item's own code; a record with this code is the same item.", "SHAFT-20", Aliases: ["Item Code", "Code", "Part No"], Width: 18),
    new("Name", "Name", true, Example: "Shaft 20 mm", Aliases: ["Item Name"], Width: 34),
    new("ItemType", "Item type", Note: "Blank = Finished Good.", Example: ItemType.FinishedGood, Options: ItemType.All, Aliases: ["Type"]),
    new("Category", "Category", Note: "A new name is added to Master › Categories.", Example: "Shafts", Lookup: "categories"),
    new("UomId", "Unit", Note: "Code of a unit in Master › Units of Measure.", Example: "NOS", Lookup: "units", Aliases: ["UOM", "Unit of Measure"], Width: 9),
    new("HsnCode", "HSN / SAC", Note: "4 to 8 digits. A new code is added to Master › HSN / SAC Codes.", Example: "84831099", Aliases: ["HSN", "HSN Code", "SAC"], Width: 12),
    new("TaxRate", "GST %", Note: "Blank on a new item = the rate of its HSN / SAC code.", Example: "18", Aliases: ["GST", "Tax", "GST Rate"], Percent: true, Width: 9),
    new("UnitPrice", "Sales price", Note: "₹ per unit, without GST.", Example: "1250", Aliases: ["Price", "Unit Price", "Rate"], Width: 13),
    new("StandardCost", "Standard cost", Note: "₹ per unit.", Example: "900", Aliases: ["Cost"], Width: 14),
    new("ReorderLevel", "Reorder level", Example: "20", Width: 13),
    new("LeadTimeDays", "Lead time (days)", Example: "7", Aliases: ["Lead time"], Width: 15),
    new("MaterialId", "Material", Note: "Code of a grade in Master › Materials.", Example: "EN8", Lookup: "materials"),
    new("DrawingNo", "Drawing no.", Example: "DRG-1042", Aliases: ["Drawing Number"]),
    new("Description", "Description", Width: 34),
    Active,
    new("StockQuantity", "Opening stock", Note: "Only for new items: goes into the default store. Stock of existing items is changed with a Stock Entry.", Example: "50", Aliases: ["Stock", "Quantity", "Opening Qty"], Width: 14),
    new("OpeningRate", "Opening rate", Note: "₹ per unit the opening stock is valued at. Blank = standard cost, or the sales price if there is none.", Example: "880", Width: 13))
{
    private const int MaxOpeningStock = 10_000_000;
    private const decimal MaxRate = 10_000_000;
    private readonly List<(Product Item, int Quantity, decimal Rate)> _opening = [];
    private Dictionary<string, ItemCategory> _categories = [];
    private Dictionary<string, HsnCode> _hsn = [];

    protected override Product New() => new() { Id = Guid.NewGuid() };
    protected override void Apply(Product e, UpsertProductRequest req) => ProductService.Apply(e, req, req.Category, req.HsnCode);
    protected override bool Shows(string key) => key != "StockQuantity";
    public override bool ChangesItems => true;

    protected override async Task LookupsAsync(ErpDbContext db, CancellationToken ct)
    {
        Lookups["units"] = new("Unit", "Master › Units of Measure",
            (await db.Uoms.AsNoTracking().ToListAsync(ct)).Select(u => (u.Id, u.Code, u.Name, u.IsActive)));
        Lookups["materials"] = new("Material", "Master › Materials",
            (await db.Materials.AsNoTracking().ToListAsync(ct)).Select(m => (m.Id, m.Code, m.Name, m.IsActive)));
        _categories = (await db.ItemCategories.AsNoTracking().ToListAsync(ct)).GroupBy(c => c.Name.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First());
        _hsn = (await db.HsnCodes.AsNoTracking().ToListAsync(ct)).ToDictionary(h => h.Code);
        Suggestions["categories"] = _categories.Values.Where(c => c.IsActive).Select(c => c.Name).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Stock only for new items; category and HSN code follow the same rules as on the item screen (<see cref="ItemMasters"/>).</summary>
    protected override void Check(ErpDbContext db, RowResult row, Dictionary<string, object?> values, Product? old)
    {
        CheckStock(row, values, old);

        var code = Text(values, "HsnCode");
        HsnCode? hsn = null;
        if (code is not null && code != old?.HsnCode)
        {
            if (!ItemMasters.IsHsn(code)) row.Error(Header("HsnCode"), "The HSN / SAC code must be 4 to 8 digits.");
            else if (!_hsn.TryGetValue(code, out hsn)) hsn = new HsnCode { Code = code, Kind = HsnKind.Of(code), TaxRate = (decimal)values["TaxRate"]!, IsActive = true };
            else if (!hsn.IsActive) row.Error(Header("HsnCode"), $"HSN / SAC code {code} is inactive.");
            else if (old is null && !row.Filled.Contains("TaxRate")) values["TaxRate"] = hsn.TaxRate;
        }
        ItemCategory? category = null;
        if (Text(values, "Category") is { } name && name != old?.Category)
        {
            if (!_categories.TryGetValue(name.ToLowerInvariant(), out category)) category = new ItemCategory { Name = name, IsActive = true };
            else if (!category.IsActive && category.Name != old?.Category) row.Error(Header("Category"), $"Category {category.Name} is inactive.");
            values["Category"] = category.Name;   // the master's spelling
        }
        if (row.Failed) return;

        // Added with the first good row that uses them.
        if (category is not null && _categories.TryAdd(category.Name.ToLowerInvariant(), category))
        {
            db.Add(category);
            row.Warn(Header("Category"), $"{category.Name} is a new category: it is added to Master › Categories.");
        }
        if (hsn is not null && _hsn.TryAdd(hsn.Code, hsn))
        {
            db.Add(hsn);
            row.Warn(Header("HsnCode"), $"{hsn.Code} is a new code: it is added to Master › HSN / SAC Codes with {UploadWorkbook.Plain(hsn.TaxRate)}% GST.");
        }
    }

    private void CheckStock(RowResult row, Dictionary<string, object?> values, Product? old)
    {
        var rate = values.GetValueOrDefault("OpeningRate") as decimal?;
        var stock = (int)values["StockQuantity"]!;
        if (old is not null)
        {
            if (stock != old.StockQuantity || rate is not null)
                row.Warn(Header("StockQuantity"), $"{old.Sku} exists already: its stock stays {old.StockQuantity}. Use a Stock Entry to change it.");
            values["StockQuantity"] = old.StockQuantity;
            return;
        }
        if (stock > MaxOpeningStock) row.Error(Header("StockQuantity"), $"Opening stock must be between 0 and {MaxOpeningStock}.");
        if (rate is < 0 or > MaxRate) row.Error(Header("OpeningRate"), $"Opening rate must be between 0 and {MaxRate}.");
        if (rate is not null && stock == 0) row.Warn(Header("OpeningRate"), "There is no opening stock, so the rate isn't used.");
    }

    protected override void Applied(RowResult row, Dictionary<string, object?> values, Product e, bool isNew)
    {
        if (isNew && values["StockQuantity"] is > 0 and int quantity)
            _opening.Add((e, quantity, values.GetValueOrDefault("OpeningRate") as decimal? ?? (e.StandardCost > 0 ? e.StandardCost : e.UnitPrice)));
    }

    public override Task SavedAsync(IStockPosting posting, Guid storeId, CancellationToken ct) => posting.PostNewItemsAsync(_opening, storeId, ct);
}

/// <summary>What customers and vendors share: they have no code, so the name tells them apart, and GSTIN and state decide the tax.</summary>
internal abstract class PartySheet<T, TReq>(string key, string name, string pageKey, string route, params UploadColumn[] columns)
    : MasterSheet<T, TReq>(key, name, pageKey, route, columns) where T : class where TReq : class
{
    private Dictionary<string, string>? _gstins;   // GSTIN -> name of the party that has it
    protected abstract (string Name, string? Gstin, string? State) Party(T e);

    protected static UploadColumn State => new("State", "State", Note: "Name, short form (MH) or GST code (27). Decides CGST + SGST or IGST.", Example: "Maharashtra", Lookup: "states", Aliases: ["State Name"], Width: 18);
    protected static UploadColumn Gstin => new("TaxId", "GSTIN", Example: "27AAPFU0939F1ZV", Aliases: ["GST No", "GST Number", "Tax ID", "GSTIN / Tax ID"], Width: 19);

    protected override Task LookupsAsync(ErpDbContext db, CancellationToken ct)
    {
        Suggestions["states"] = IndianStates.All.Select(s => s.Name).Order(StringComparer.Ordinal).ToList();
        return Task.CompletedTask;
    }

    protected override void Defaults(Dictionary<string, object?> values) => values["Country"] = "India";

    protected override void Check(ErpDbContext db, RowResult row, Dictionary<string, object?> values, T? old)
    {
        _gstins ??= Existing.Select(Party).Where(p => p.Gstin is not null).GroupBy(p => p.Gstin!).ToDictionary(g => g.Key, g => g.First().Name);
        if (Text(values, "Country") is { } country && country.ToLowerInvariant() is not ("india" or "in" or "bharat")) return;
        var was = old is null ? default : Party(old);
        var typed = Text(values, "State");
        var state = IndianStates.All.FirstOrDefault(s => s.Name == IndianStates.Normalize(typed));
        if (typed is not null && state is null && typed != was.State)
            row.Error(Header("State"), $"{typed} isn't a state of India. Pick one from the list, or fill in the country.");
        if (Text(values, "TaxId")?.ToUpperInvariant() is not { } gstin) return;
        if (gstin != was.Gstin || state?.Name != IndianStates.Normalize(was.State))
        {
            if (!GstPayloads.GstinPattern().IsMatch(gstin)) row.Warn(Header("TaxId"), $"{gstin} doesn't look like a GSTIN.");
            else if (!GstPayloads.HasValidCheckDigit(gstin)) row.Warn(Header("TaxId"), $"The last character of {gstin} doesn't fit the others: check it for a typing mistake.");
            else if (state is not null && !gstin.StartsWith(state.GstCode, StringComparison.Ordinal)) row.Warn(Header("State"), $"The GSTIN {gstin} isn't from {state.Name}.");
        }
        if (gstin == was.Gstin) return;
        if (_gstins.TryGetValue(gstin, out var other)) row.Warn(Header("TaxId"), $"{other} has the GSTIN {gstin} as well.");
        else if (!row.Failed) _gstins[gstin] = Text(values, "Name")!;
    }
}

internal sealed class CustomerSheet() : PartySheet<Customer, UpsertCustomerRequest>("customers", "Customers", PageKeys.Customers, "/master/customers",
    new("Name", "Name", true, "A customer with this name is the same one.", "Sharma Industries", Aliases: ["Customer", "Customer Name"], Width: 32),
    new("ContactPerson", "Contact person", Example: "Anita Sharma", Width: 20),
    new("Phone", "Phone", Example: "9000090000", Aliases: ["Mobile", "Phone No"]),
    new("Email", "Email", Example: "accounts@example.com", Aliases: ["E-mail", "Email ID"], Width: 26),
    Gstin,
    new("Address", "Address", Example: "Plot 12, MIDC", Width: 36),
    new("City", "City", Example: "Pune"),
    State,
    new("PostalCode", "PIN code", Example: "411019", Aliases: ["Pincode", "PIN", "Postal Code"], Width: 11),
    new("Country", "Country", Note: "Blank = India for a new customer.", Example: "India", Width: 12),
    new("PaymentTermsDays", "Payment terms (days)", Example: "30", Aliases: ["Payment terms", "Credit days"], Width: 21))
{
    protected override Customer New() => new() { Id = Guid.NewGuid() };
    protected override void Apply(Customer e, UpsertCustomerRequest req) => CustomersController.Apply(e, req);
    protected override (string, string?, string?) Party(Customer e) => (e.Name, e.TaxId, e.State);
}

internal sealed class VendorSheet() : PartySheet<Vendor, UpsertVendorRequest>("vendors", "Vendors", PageKeys.Vendors, "/master/vendors",
    new("Name", "Name", true, "A vendor with this name is the same one.", "Steel Traders", Aliases: ["Vendor", "Vendor Name", "Supplier", "Supplier Name"], Width: 32),
    new("ContactPerson", "Contact person", Example: "Ravi Patil", Width: 20),
    new("Phone", "Phone", Example: "9000090000", Aliases: ["Mobile", "Phone No"]),
    new("Email", "Email", Example: "sales@example.com", Aliases: ["E-mail", "Email ID"], Width: 26),
    Gstin,
    new("Pan", "PAN", Example: "AAPFU0939F", Aliases: ["PAN No"], Width: 13),
    new("Address", "Address", Example: "Plot 12, MIDC", Width: 36),
    new("City", "City", Example: "Pune"),
    State,
    new("PostalCode", "PIN code", Example: "411019", Aliases: ["Pincode", "PIN", "Postal Code"], Width: 11),
    new("Country", "Country", Note: "Blank = India for a new vendor.", Example: "India", Width: 12),
    new("PaymentTermsDays", "Payment terms (days)", Example: "30", Aliases: ["Payment terms", "Credit days"], Width: 21),
    new("BankName", "Bank name", Example: "HDFC Bank", Aliases: ["Bank"], Width: 20),
    new("BankAccountNo", "Account number", Note: "As text: Excel rounds numbers of more than 15 digits.", Example: "50100012345678", Aliases: ["Account No", "Bank Account No"], Width: 22),
    new("BankIfsc", "IFSC", Example: "HDFC0001234", Aliases: ["IFSC Code"], Width: 14),
    new("Notes", "Notes", Width: 34))
{
    protected override Vendor New() => new() { Id = Guid.NewGuid() };
    protected override void Apply(Vendor e, UpsertVendorRequest req) => VendorsController.Apply(e, req);
    protected override (string, string?, string?) Party(Vendor e) => (e.Name, e.TaxId, e.State);
}

internal sealed class HsnSheet() : MasterSheet<HsnCode, UpsertHsnCodeRequest>("hsn-codes", "HSN / SAC Codes", PageKeys.HsnCodes, "/master/hsn-codes",
    new("Code", "Code", true, "4 to 8 digits, as text so a leading 0 stays.", "84831099", Aliases: ["HSN", "HSN Code", "SAC", "HSN / SAC"], Width: 12),
    new("Description", "Description", Example: "Transmission shafts", Width: 44),
    new("TaxRate", "GST %", true, "0 for goods without GST.", "18", Aliases: ["GST", "Tax", "GST Rate"], Percent: true, Width: 10),
    new("Kind", "Kind", Note: "HSN for goods, SAC for services. Blank = SAC for codes that start with 99, else HSN.", Example: "HSN", Options: HsnKind.All, Width: 9),
    Active)
{
    protected override HsnCode New() => new() { Id = Guid.NewGuid() };
    protected override void Apply(HsnCode e, UpsertHsnCodeRequest req) => ItemMasterService.Apply(e, req);
}

internal sealed class MaterialSheet() : MasterSheet<Material, UpsertMaterialRequest>("materials", "Materials", PageKeys.Materials, "/master/materials",
    new("Code", "Code", true, "Saved in capitals.", "EN8", Aliases: ["Material", "Grade"], Width: 14),
    new("Name", "Name", true, Example: "Medium carbon steel", Width: 32),
    new("Specification", "Specification", Example: "BS 970 080M40", Aliases: ["Spec"], Width: 28),
    new("Density", "Density", Note: "g/cm³.", Example: "7.85", Aliases: ["Density (g/cm3)", "Density (g/cm³)"], Decimals: 4, Width: 10),
    Active)
{
    protected override Material New() => new() { Id = Guid.NewGuid() };
    protected override void Apply(Material e, UpsertMaterialRequest req)
    {
        e.Code = req.Code.ToUpperInvariant();
        EngineeringMasterService.Apply(e, req);
    }
}

internal sealed class ProcessSheet() : MasterSheet<ManufacturingProcess, UpsertProcessRequest>("processes", "Processes", PageKeys.Processes, "/master/processes",
    new("Code", "Code", true, "Saved in capitals.", "TURN", Aliases: ["Process"], Width: 14),
    new("Name", "Name", true, Example: "CNC turning", Width: 30),
    new("Kind", "Kind", Note: "Blank = In-house.", Example: ProcessKind.InHouse, Options: ProcessKind.All, Width: 13),
    new("HourlyRate", "Rate per hour", Note: "₹, for costing.", Example: "450", Aliases: ["Hourly rate", "Rate"], Width: 14),
    new("Description", "Description", Width: 36),
    Active)
{
    protected override ManufacturingProcess New() => new() { Id = Guid.NewGuid() };
    protected override void Defaults(Dictionary<string, object?> values) => values["Kind"] = ProcessKind.InHouse;
    protected override void Apply(ManufacturingProcess e, UpsertProcessRequest req)
    {
        e.Code = req.Code.ToUpperInvariant();
        EngineeringMasterService.Apply(e, req);
    }
}

internal sealed class MachineSheet() : MasterSheet<Machine, UpsertMachineRequest>("machines", "Machines", PageKeys.Machines, "/maintenance/machines",
    new("Code", "Code", true, "Saved in capitals.", "CNC-01", Aliases: ["Machine", "Machine No", "Machine Code"], Width: 14),
    new("Name", "Name", true, Example: "CNC lathe", Aliases: ["Machine Name"], Width: 28),
    new("ProcessId", "Process", Note: "Code of a process in Master › Processes.", Example: "TURN", Lookup: "processes"),
    new("Make", "Make", Example: "Ace"),
    new("Model", "Model", Example: "LT-20"),
    new("SerialNo", "Serial no.", Aliases: ["Serial Number"]),
    new("Location", "Location", Example: "Shop 1"),
    new("Capacity", "Capacity", Example: "Ø200 × 500 mm", Width: 20),
    new("InstalledOn", "Installed on", Note: "A date, day first.", Example: "31-12-2026", Aliases: ["Installation date"], Width: 13),
    new("Remarks", "Remarks", Width: 34),
    Active)
{
    protected override Machine New() => new() { Id = Guid.NewGuid() };
    protected override void Apply(Machine e, UpsertMachineRequest req) => GeneralMasterService.Apply(e, req);
    protected override async Task LookupsAsync(ErpDbContext db, CancellationToken ct) =>
        Lookups["processes"] = new("Process", "Master › Processes",
            (await db.Processes.AsNoTracking().ToListAsync(ct)).Select(p => (p.Id, p.Code, p.Name, p.IsActive)));
}
