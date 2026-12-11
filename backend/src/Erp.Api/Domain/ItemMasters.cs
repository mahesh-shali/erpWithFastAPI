namespace Erp.Api.Domain;

/// <summary>
/// Master › Inventory › Categories (ROADMAP.md Phase 3): the list item categories are picked from. Items keep the category
/// <b>name</b> in <c>products.category</c> (the AI, Analytics and the ML answer key read that column), so the master is the
/// list of allowed names: saving an item with a new name adds it here, renaming one renames it on every item, and a
/// category in use can't be deleted (make it inactive: it then can't be given to more items).
/// </summary>
public class ItemCategory : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Name { get; set; } = default!;
    public string? Description { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>HSN (goods) or SAC (services: codes starting 99).</summary>
public static class HsnKind
{
    public const string Hsn = "HSN";
    public const string Sac = "SAC";
    public static readonly string[] All = [Hsn, Sac];

    /// <summary>Services Accounting Codes are chapter 99.</summary>
    public static string Of(string code) => code.StartsWith("99", StringComparison.Ordinal) ? Sac : Hsn;
}

/// <summary>
/// Master › Inventory › HSN / SAC codes with their GST rate. Items keep the code as text in <c>products.hsn_code</c> (it is
/// printed on invoices); picking a code on an item fills its GST %, and changing a code's rate can be applied to its items.
/// </summary>
public class HsnCode : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    /// <summary>4 to 8 digits.</summary>
    public string Code { get; set; } = default!;
    public string Kind { get; set; } = HsnKind.Hsn;
    public string? Description { get; set; }
    /// <summary>GST % (CGST + SGST, or IGST).</summary>
    public decimal TaxRate { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public const string Pattern = "^[0-9]{4,8}$";
}
