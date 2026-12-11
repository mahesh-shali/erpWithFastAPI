namespace Erp.Api.Domain;

/// <summary>
/// Master › Engineering › Materials (ROADMAP.md Phase 3): material grades items are made of (EN8, SS304, Al 6061…), with the
/// standard they follow and their density, so a part's weight can be worked out from its size. An item may name one
/// (<see cref="Product.MaterialId"/>); a material on items can't be deleted.
/// </summary>
public class Material : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    /// <summary>Grade, e.g. EN8.</summary>
    public string Code { get; set; } = default!;
    public string Name { get; set; } = default!;
    /// <summary>Standard / specification, e.g. IS 1570, ASTM A240.</summary>
    public string? Specification { get; set; }
    /// <summary>g/cm³ (7.85 for steel); null if not known.</summary>
    public decimal? Density { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Where a process is done: on our own machines or by a subcontractor (sent out on a Subcontract P.O.).</summary>
public static class ProcessKind
{
    public const string InHouse = "In-house";
    public const string Subcontract = "Subcontract";
    public static readonly string[] All = [InHouse, Subcontract];
}

/// <summary>
/// Master › Engineering › Processes: the operations parts go through (Turning, Milling, Heat treatment…), with the hourly
/// rate used for costing. Bills of materials list them as the item's routing.
/// </summary>
public class ManufacturingProcess : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Code { get; set; } = default!;
    public string Name { get; set; } = default!;
    public string Kind { get; set; } = ProcessKind.InHouse;
    /// <summary>₹ per hour (machine + operator), for costing.</summary>
    public decimal HourlyRate { get; set; }
    public string? Description { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
