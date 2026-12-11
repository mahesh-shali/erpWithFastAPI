namespace Erp.Api.Domain;

/// <summary>Draft (editable) → Active (the one in use; at most one per item) → Obsolete (replaced by a newer revision).</summary>
public static class BomStatus
{
    public const string Draft = "Draft";
    public const string Active = "Active";
    public const string Obsolete = "Obsolete";
    public static readonly string[] All = [Draft, Active, Obsolete];
}

/// <summary>
/// Production › Engineering › Bill of Materials (ROADMAP.md Phase 3): what one batch of <see cref="OutputQuantity"/> of a
/// finished or semi-finished item is made from (components, with scrap allowance) and how (the routing: processes in
/// sequence with set-up and cycle times). Revisions 1, 2, … per item; only a draft can be edited, activating one makes the
/// previous active revision obsolete. Work orders take their materials from the active one ("Fill from BOM").
/// A component may itself have a BOM (a sub-assembly); an item can never end up inside its own tree.
/// </summary>
public class Bom : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    public int Revision { get; set; }
    public string Status { get; set; } = BomStatus.Draft;
    /// <summary>The quantity of the item the components and times are for (usually 1).</summary>
    public decimal OutputQuantity { get; set; } = 1;
    public string? Remarks { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ActivatedAt { get; set; }
    public DateTime? ObsoletedAt { get; set; }
    public List<BomLine> Lines { get; set; } = [];
    public List<BomOperation> Operations { get; set; } = [];
}

public class BomLine : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid BomId { get; set; }
    public int LineNo { get; set; }
    /// <summary>The component (raw material, consumable or sub-assembly).</summary>
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    /// <summary>Per <see cref="Bom.OutputQuantity"/>; may be fractional (0.25 KG).</summary>
    public decimal Quantity { get; set; }
    /// <summary>Extra % issued for losses: the work order takes quantity × (1 + scrap / 100).</summary>
    public decimal ScrapPercent { get; set; }
    public string? Remarks { get; set; }
}

/// <summary>One step of the routing.</summary>
public class BomOperation : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid BomId { get; set; }
    /// <summary>Order of the steps (10, 20, 30…); unique within the BOM.</summary>
    public int Sequence { get; set; }
    public Guid ProcessId { get; set; }
    public ManufacturingProcess? Process { get; set; }
    /// <summary>Once per batch.</summary>
    public decimal SetupMinutes { get; set; }
    /// <summary>Per unit of the item.</summary>
    public decimal CycleMinutes { get; set; }
    public string? Remarks { get; set; }
}
