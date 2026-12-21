namespace Erp.Api.Domain;

/// <param name="GstCode">First two digits of a GSTIN registered there.</param>
public sealed record IndianState(string GstCode, string Name, string[] Aliases);

/// <summary>
/// The states and union territories of GST. A fixed list, not a master: the state decides CGST + SGST or IGST, so "MH",
/// "maharashtra" and "Maharashtra" must be the same one. The web list is src/components/IndianStates.tsx.
/// </summary>
public static class IndianStates
{
    public static readonly IndianState[] All =
    [
        new("01", "Jammu and Kashmir", ["JK", "J and K"]), new("02", "Himachal Pradesh", ["HP"]), new("03", "Punjab", ["PB"]),
        new("04", "Chandigarh", ["CH"]), new("05", "Uttarakhand", ["UK", "UT", "UA", "Uttaranchal"]), new("06", "Haryana", ["HR"]),
        new("07", "Delhi", ["DL", "New Delhi", "NCT of Delhi"]), new("08", "Rajasthan", ["RJ"]), new("09", "Uttar Pradesh", ["UP"]),
        new("10", "Bihar", ["BR"]), new("11", "Sikkim", ["SK"]), new("12", "Arunachal Pradesh", ["AR"]), new("13", "Nagaland", ["NL"]),
        new("14", "Manipur", ["MN"]), new("15", "Mizoram", ["MZ"]), new("16", "Tripura", ["TR"]), new("17", "Meghalaya", ["ML"]),
        new("18", "Assam", ["AS"]), new("19", "West Bengal", ["WB"]), new("20", "Jharkhand", ["JH"]), new("21", "Odisha", ["OD", "OR", "Orissa"]),
        new("22", "Chhattisgarh", ["CG", "CT", "Chattisgarh"]), new("23", "Madhya Pradesh", ["MP"]), new("24", "Gujarat", ["GJ"]),
        new("26", "Dadra and Nagar Haveli and Daman and Diu", ["DN", "DD", "DNH", "DNHDD", "Daman and Diu", "Dadra and Nagar Haveli"]),
        new("27", "Maharashtra", ["MH"]), new("29", "Karnataka", ["KA"]), new("30", "Goa", ["GA"]), new("31", "Lakshadweep", ["LD"]),
        new("32", "Kerala", ["KL"]), new("33", "Tamil Nadu", ["TN", "Tamilnadu"]), new("34", "Puducherry", ["PY", "Pondicherry"]),
        new("35", "Andaman and Nicobar Islands", ["AN", "Andaman and Nicobar"]), new("36", "Telangana", ["TG", "TS"]),
        new("37", "Andhra Pradesh", ["AP"]), new("38", "Ladakh", ["LA"]),
    ];

    private static readonly Dictionary<string, string> ByKey = All
        .SelectMany(s => s.Aliases.Append(s.Name).Append(s.GstCode).Select(k => (Key: Key(k), s.Name)))
        .ToDictionary(x => x.Key, x => x.Name);

    /// <summary>The state's official name; text that isn't an Indian state (a foreign one, a typo) comes back trimmed, blank as null.</summary>
    public static string? Normalize(string? state) =>
        string.IsNullOrWhiteSpace(state) ? null : ByKey.GetValueOrDefault(Key(state), state.Trim());

    /// <summary>For an address: only Indian ones (or with no country) are matched, so Georgia's "GA" doesn't turn into Goa.</summary>
    public static string? Normalize(string? state, string? country) =>
        string.IsNullOrWhiteSpace(country) || country.Trim().ToLowerInvariant() is "india" or "in" or "bharat"
            ? Normalize(state) : state?.Trim() is { Length: > 0 } s ? s : null;

    private static string Key(string s) =>
        string.Join(' ', s.Replace("&", " and ").Replace(".", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
}
