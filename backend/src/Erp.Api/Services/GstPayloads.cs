using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Erp.Api.Contracts;
using Erp.Api.Domain;

namespace Erp.Api.Services;

/// <summary>
/// The government's e-invoice (INV-01, version 1.1) and e-way bill data of a sales invoice. Checks what the portal would
/// refuse anyway, so people read "Enter the PIN code in Settings › Company" instead of an error number.
/// </summary>
public static partial class GstPayloads
{
    public static readonly string[] Modes = ["Road", "Rail", "Air", "Ship"];

    [GeneratedRegex(@"^\d{2}[A-Z]{5}\d{4}[A-Z][1-9A-Z]Z[0-9A-Z]$")]
    internal static partial Regex GstinPattern();
    [GeneratedRegex(@"^[A-Z0-9]{4,15}$")]
    private static partial Regex VehiclePattern();
    [GeneratedRegex(@"^\d{4}(\d{2}){0,2}$")]
    internal static partial Regex HsnPattern();

    /// <summary>The unit codes of the GST portals.</summary>
    private static readonly HashSet<string> Units =
    [
        "BAG", "BAL", "BDL", "BKL", "BOU", "BOX", "BTL", "BUN", "CAN", "CBM", "CCM", "CMS", "CTN", "DOZ", "DRM", "GGK", "GMS", "GRS", "GYD",
        "KGS", "KLR", "KME", "LTR", "MTR", "MLT", "MTS", "NOS", "OTH", "PAC", "PCS", "PRS", "QTL", "ROL", "SET", "SQF", "SQM", "SQY", "TBS",
        "TGM", "THD", "TON", "TUB", "UGS", "UNT", "YDS",
    ];
    private static readonly Dictionary<string, string> UnitAliases = new()
    {
        ["KG"] = "KGS", ["G"] = "GMS", ["GM"] = "GMS", ["M"] = "MTR", ["MT"] = "MTS", ["L"] = "LTR", ["LT"] = "LTR", ["ML"] = "MLT", ["NO"] = "NOS",
        ["PC"] = "PCS", ["CM"] = "CMS", ["PR"] = "PRS", ["PAIR"] = "PRS", ["PKT"] = "PAC", ["ROLL"] = "ROL", ["UNIT"] = "UNT", ["EA"] = "NOS",
    };

    /// <summary>The 15th character of a GSTIN is worked out from the first 14, so a mistyped one can be told without asking the portal.</summary>
    internal static bool HasValidCheckDigit(string gstin)
    {
        const string chars = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        var sum = 0;
        for (var i = 0; i < 14; i++)
        {
            var p = chars.IndexOf(gstin[i]) * (i % 2 == 0 ? 1 : 2);
            sum += p / 36 + p % 36;
        }
        return gstin[14] == chars[(36 - sum % 36) % 36];
    }

    public static string Unit(string? code)
    {
        var u = (code ?? "NOS").Trim().ToUpperInvariant();
        return Units.Contains(u) ? u : UnitAliases.GetValueOrDefault(u, "OTH");
    }

    private sealed record Party(string Gstin, string Name, string Address, string City, int Pin, string StateCode);

    private static string Date(DateOnly d) => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max].TrimEnd();
    private static string OneLine(string s) => string.Join(", ", s.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    internal static string? StateCode(string? state, string? country = null) =>
        IndianStates.Normalize(state, country) is { } name ? IndianStates.All.FirstOrDefault(s => s.Name == name)?.GstCode : null;
    private static bool IsPin(string? s) => s is { Length: 6 } && s[0] != '0' && s.All(char.IsAsciiDigit);
    private static bool IsService(SalesInvoiceLine l) => l.HsnCode?.Trim().StartsWith("99", StringComparison.Ordinal) == true;

    private static Party Seller(CompanyDto co)
    {
        const string where = "in Settings › Company";
        var gstin = co.TaxId?.Trim().ToUpperInvariant() ?? "";
        if (!GstinPattern().IsMatch(gstin)) throw new DomainException($"Enter your company's 15-character GSTIN {where} first.");
        if (StateCode(co.State) is not { } state) throw new DomainException($"Choose your company's state {where} first.");
        if (gstin[..2] != state) throw new DomainException($"Your GSTIN belongs to another state than {co.State}. Correct it {where}.");
        if (string.IsNullOrWhiteSpace(co.Address) || co.City is not { Length: >= 3 } || !IsPin(co.PostalCode))
            throw new DomainException($"Enter your company's address, city and PIN code {where} first.");
        return new Party(gstin, co.Name, OneLine(co.Address), co.City, int.Parse(co.PostalCode!, CultureInfo.InvariantCulture), state);
    }

    /// <summary>Name, GSTIN and state as frozen on the invoice; the address parts from the customer master (the invoice keeps one text).</summary>
    private static Party Buyer(SalesInvoice inv, Customer c, bool needGstin)
    {
        const string where = "in Master › Customers";
        if (inv.InvoiceType == InvoiceType.Export)
            return new Party("URP", inv.BillingName, OneLine(c.Address ?? inv.BillingAddress ?? inv.BillingName),
                c.City ?? inv.DestinationCountry ?? inv.BillingCountry ?? c.Country ?? "Overseas", 999999, "96");
        var gstin = inv.BillingTaxId?.Trim().ToUpperInvariant() ?? "";
        if (gstin.Length == 0 && needGstin)
            throw new DomainException("This customer has no GSTIN on the invoice: e-invoices are only for registered customers and exports.");
        if (gstin.Length > 0 && !GstinPattern().IsMatch(gstin)) throw new DomainException($"The customer's GSTIN {gstin} on the invoice is not valid.");
        if (StateCode(inv.BillingState, inv.BillingCountry) is not { } state) throw new DomainException("The invoice has no Indian state for the customer.");
        if (gstin.Length > 0 && gstin[..2] != state)
            throw new DomainException($"The customer's GSTIN belongs to another state than {inv.BillingState}.");
        if (string.IsNullOrWhiteSpace(c.Address) || c.City is not { Length: >= 3 } || !IsPin(c.PostalCode))
            throw new DomainException($"Enter the customer's address, city and PIN code {where} first.");
        return new Party(gstin.Length > 0 ? gstin : "URP", inv.BillingName, OneLine(c.Address), c.City, int.Parse(c.PostalCode!, CultureInfo.InvariantCulture), state);
    }

    private static JsonObject Json(Party p)
    {
        if (p.Address.Length < 3 || p.Name.Length < 3) throw new DomainException($"The name and address of {p.Name} need at least 3 characters.");
        return new JsonObject
        {
            ["Gstin"] = p.Gstin, ["LglNm"] = Cut(p.Name, 100), ["Addr1"] = Cut(p.Address, 100), ["Loc"] = Cut(p.City, 50), ["Pin"] = p.Pin, ["Stcd"] = p.StateCode,
        };
    }

    /// <summary>Half each, the odd paisa on SGST, like the printed invoice.</summary>
    internal static (decimal Cgst, decimal Sgst, decimal Igst) Split(decimal tax, bool interState)
    {
        if (interState) return (0, 0, tax);
        var half = Money.R2(tax / 2);
        return (half, tax - half, 0);
    }

    private static string Hsn(SalesInvoiceLine l)
    {
        var hsn = l.HsnCode?.Trim() ?? "";
        return HsnPattern().IsMatch(hsn) ? hsn : throw new DomainException($"{l.Product!.Name} has no valid HSN / SAC code (4, 6 or 8 digits) on this invoice.");
    }

    private static bool InterState(SalesInvoice inv, CompanyDto co, Customer customer) =>
        inv.InvoiceType == InvoiceType.Export || SalesInvoiceService.IsInterState(co.State, inv.BillingState, inv.BillingCountry);

    public static JsonObject Invoice(SalesInvoice inv, CompanyDto co, Customer customer)
    {
        var seller = Seller(co);
        var buyer = Buyer(inv, customer, needGstin: true);
        if (seller.Gstin == buyer.Gstin) throw new DomainException("The customer has your own GSTIN.");
        var inter = InterState(inv, co, customer);
        var export = inv.InvoiceType == InvoiceType.Export;
        var buyerJson = Json(buyer);
        buyerJson["Pos"] = buyer.StateCode;

        decimal cgst = 0, sgst = 0, igst = 0;
        var items = new JsonArray();
        foreach (var l in inv.Lines.OrderBy(l => l.LineNo))
        {
            var t = Split(l.TaxAmount, inter);
            (cgst, sgst, igst) = (cgst + t.Cgst, sgst + t.Sgst, igst + t.Igst);
            var gross = Money.R2(l.Quantity * l.Rate);
            items.Add(new JsonObject
            {
                ["SlNo"] = l.LineNo.ToString(CultureInfo.InvariantCulture), ["PrdDesc"] = Cut(l.Product!.Name, 300), ["IsServc"] = IsService(l) ? "Y" : "N",
                ["HsnCd"] = Hsn(l), ["Qty"] = l.Quantity, ["Unit"] = Unit(l.Product.Uom?.Code), ["UnitPrice"] = l.Rate, ["TotAmt"] = gross,
                ["Discount"] = gross - l.Amount, ["AssAmt"] = l.Amount, ["GstRt"] = l.TaxRate,
                ["CgstAmt"] = t.Cgst, ["SgstAmt"] = t.Sgst, ["IgstAmt"] = t.Igst, ["TotItemVal"] = l.Total,
            });
        }
        var body = new JsonObject
        {
            ["Version"] = "1.1",
            ["TranDtls"] = new JsonObject
            {
                ["TaxSch"] = "GST", ["SupTyp"] = !export ? "B2B" : inv.ExportTaxMode == ExportTaxMode.Lut ? "EXPWOP" : "EXPWP",
                ["RegRev"] = "N", ["IgstOnIntra"] = "N",
            },
            ["DocDtls"] = new JsonObject { ["Typ"] = "INV", ["No"] = inv.Number, ["Dt"] = Date(inv.InvoiceDate) },
            ["SellerDtls"] = Json(seller),
            ["BuyerDtls"] = buyerJson,
            ["ItemList"] = items,
            ["ValDtls"] = new JsonObject
            {
                ["AssVal"] = inv.Lines.Sum(l => l.Amount), ["CgstVal"] = cgst, ["SgstVal"] = sgst, ["IgstVal"] = igst,
                ["RndOffAmt"] = inv.RoundOff, ["TotInvVal"] = inv.GrandTotal,
            },
        };
        if (export)
        {
            var x = new JsonObject { ["ForCur"] = inv.CurrencyCode };
            if (inv.ShippingBillNo is not null) x["ShipBNo"] = inv.ShippingBillNo;
            if (inv.ShippingBillDate is { } d) x["ShipBDt"] = Date(d);
            body["ExpDtls"] = x;
        }
        return body;
    }

    /// <summary>The goods go somewhere else than the billing address (always for exports: they go to a port).</summary>
    public static bool NeedsDeliveryPlace(SalesInvoice inv) =>
        inv.InvoiceType == InvoiceType.Export
        || (!string.IsNullOrWhiteSpace(inv.ShippingAddress) && Squash(inv.ShippingAddress) != Squash(inv.BillingAddress));

    private static string Squash(string? s) => string.Concat((s ?? "").Where(char.IsLetterOrDigit)).ToUpperInvariant();

    private sealed record Transport(string? Mode, string? Vehicle, string? Id, string? Name, string? DocNo, DateOnly? DocDate, bool Odc);

    private static Transport Check(GenerateEWayBillRequest r, SalesInvoice inv)
    {
        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        if (!Modes.Contains(r.Mode)) throw new DomainException("Transport is by Road, Rail, Air or Ship.");
        var vehicle = Clean(r.VehicleNo)?.Replace(" ", "").Replace("-", "").ToUpperInvariant();
        var id = Clean(r.TransporterId)?.ToUpperInvariant();
        var docNo = Clean(r.TransportDocNo);
        if (id is not null && id.Length != 15) throw new DomainException("The transporter's GSTIN or enrolment number has 15 characters.");
        if (r.Mode == "Road")
        {
            if (vehicle is null && id is null) throw new DomainException("Enter the vehicle number, or the transporter who will add it.");
            if (vehicle is not null && !VehiclePattern().IsMatch(vehicle)) throw new DomainException("The vehicle number is not valid.");
        }
        else
        {
            vehicle = null;
            if (docNo is null || r.TransportDocDate is null)
                throw new DomainException($"By {r.Mode.ToLowerInvariant()}, enter the transport document's number and date.");
        }
        if (r.TransportDocDate < inv.InvoiceDate) throw new DomainException("The transport document can't be older than the invoice.");
        // By road without a vehicle only Part A is filed: the transporter fills in Part B.
        return new Transport(r.Mode == "Road" && vehicle is null ? null : r.Mode, vehicle, id, Clean(r.TransporterName), docNo, r.TransportDocDate, r.OverDimensional);
    }

    public static string Describe(GenerateEWayBillRequest r) => string.Join(" · ", new[]
    {
        r.Mode, r.VehicleNo?.Trim().ToUpperInvariant(), r.TransporterName?.Trim(), r.TransporterId?.Trim().ToUpperInvariant(), r.TransportDocNo?.Trim(),
        r.DistanceKm > 0 ? $"{r.DistanceKm} km" : null, r.DeliverTo is { } d ? $"to {d.City.Trim()} {d.PostalCode}" : null,
    }.Where(s => !string.IsNullOrEmpty(s)));

    private static JsonObject? Place(GenerateEWayBillRequest r, SalesInvoice inv)
    {
        if (r.DeliverTo is not { } d)
            return NeedsDeliveryPlace(inv) ? throw new DomainException("Enter the place the goods are delivered to.") : null;
        if (StateCode(d.State) is not { } state) throw new DomainException("Choose the state the goods are delivered to.");
        return new JsonObject
        {
            ["Addr1"] = Cut(OneLine(d.Address), 100), ["Loc"] = Cut(d.City.Trim(), 50), ["Pin"] = int.Parse(d.PostalCode, CultureInfo.InvariantCulture), ["Stcd"] = state,
        };
    }

    private static void EnsureGoods(SalesInvoice inv)
    {
        if (inv.Lines.All(IsService)) throw new DomainException("This invoice has only services: no goods move, so there is no e-way bill.");
    }

    /// <summary>E-way bill of an invoice that has an IRN: the portal takes everything but the transport from the e-invoice.</summary>
    public static JsonObject EWayBillByIrn(string irn, GenerateEWayBillRequest r, SalesInvoice inv)
    {
        EnsureGoods(inv);
        var t = Check(r, inv);
        var body = new JsonObject { ["Irn"] = irn, ["Distance"] = r.DistanceKm };
        if (t.Mode is not null) body["TransMode"] = (Array.IndexOf(Modes, t.Mode) + 1).ToString(CultureInfo.InvariantCulture);
        if (t.Vehicle is not null) (body["VehNo"], body["VehType"]) = (t.Vehicle, t.Odc ? "O" : "R");
        AddTransporter(body, t);
        if (Place(r, inv) is { } place) body["ExpShipDtls"] = place;
        return body;
    }

    /// <summary>E-way bill without an e-invoice: unregistered customers, and companies below the e-invoice turnover.</summary>
    public static JsonObject EWayBill(GenerateEWayBillRequest r, SalesInvoice inv, CompanyDto co, Customer customer)
    {
        EnsureGoods(inv);
        if (inv.InvoiceType == InvoiceType.Export) throw new DomainException("Generate the e-invoice of this export first.");
        var t = Check(r, inv);
        var seller = Seller(co);
        var buyer = Buyer(inv, customer, needGstin: false);
        var inter = InterState(inv, co, customer);
        var place = Place(r, inv);
        decimal cgst = 0, sgst = 0, igst = 0;
        var items = new JsonArray();
        foreach (var l in inv.Lines.OrderBy(l => l.LineNo))
        {
            var x = Split(l.TaxAmount, inter);
            (cgst, sgst, igst) = (cgst + x.Cgst, sgst + x.Sgst, igst + x.Igst);
            items.Add(new JsonObject
            {
                ["ProdName"] = Cut(l.Product!.Name, 100), ["HsnCd"] = Hsn(l), ["Qty"] = l.Quantity, ["Unit"] = Unit(l.Product.Uom?.Code), ["AssAmt"] = l.Amount,
                ["CgstRt"] = inter ? 0 : l.TaxRate / 2, ["CgstAmt"] = x.Cgst, ["SgstRt"] = inter ? 0 : l.TaxRate / 2, ["SgstAmt"] = x.Sgst,
                ["IgstRt"] = inter ? l.TaxRate : 0, ["IgstAmt"] = x.Igst,
            });
        }
        var body = new JsonObject
        {
            ["DocumentNumber"] = inv.Number, ["DocumentType"] = "INV", ["DocumentDate"] = Date(inv.InvoiceDate),
            ["SupplyType"] = "OUTWARD", ["SubSupplyType"] = "SUPPLY", ["TransactionType"] = place is null ? "1" : "2",
            ["SellerDtls"] = Json(seller), ["BuyerDtls"] = Json(buyer), ["ItemList"] = items,
            ["TotalAssessableAmount"] = inv.Lines.Sum(l => l.Amount), ["TotalCgstAmount"] = cgst, ["TotalSgstAmount"] = sgst, ["TotalIgstAmount"] = igst,
            ["OtherAmount"] = inv.RoundOff, ["TotalInvoiceAmount"] = inv.GrandTotal, ["Distance"] = r.DistanceKm,
        };
        if (t.Mode is not null) body["TransMode"] = t.Mode.ToUpperInvariant();
        if (t.Vehicle is not null) (body["VehNo"], body["VehType"]) = (t.Vehicle, t.Odc ? "ODC" : "REGULAR");
        AddTransporter(body, t);
        if (place is not null)
        {
            (place["Gstin"], place["LglNm"]) = (buyer.Gstin, Cut(buyer.Name, 100));
            body["ExpShipDtls"] = place;
        }
        return body;
    }

    private static void AddTransporter(JsonObject body, Transport t)
    {
        if (t.Id is not null) body["TransId"] = t.Id;
        if (t.Name is not null) body["TransName"] = t.Name;
        if (t.DocNo is not null) body["TransDocNo"] = t.DocNo;
        if (t.DocDate is { } d) body["TransDocDt"] = Date(d);
    }
}
