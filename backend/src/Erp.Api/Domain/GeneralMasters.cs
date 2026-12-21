namespace Erp.Api.Domain;

/// <summary>
/// Maintenance › Machine Register (ROADMAP.md Phase 3): the machines of the shop floor. Breakdowns, preventive maintenance and
/// job cards (Phases 4 and 6) will point at them, so a machine is retired (inactive) rather than deleted once used.
/// </summary>
public class Machine : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    /// <summary>Number painted on the machine, e.g. CNC-01. Stored upper-case.</summary>
    public string Code { get; set; } = default!;
    public string Name { get; set; } = default!;
    /// <summary>The process it does (Master › Engineering › Processes), if it is one.</summary>
    public Guid? ProcessId { get; set; }
    public ManufacturingProcess? Process { get; set; }
    public string? Make { get; set; }
    public string? Model { get; set; }
    public string? SerialNo { get; set; }
    /// <summary>Bay / shop it stands in.</summary>
    public string? Location { get; set; }
    /// <summary>Size or capacity as people say it: "Ø250 × 500 mm", "100 T".</summary>
    public string? Capacity { get; set; }
    public DateOnly? InstalledOn { get; set; }
    public string? Remarks { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Master › General › Rejection Reasons: what inspectors pick from. The inspection keeps a copy of the text, so renaming or
/// deleting a reason never changes a recorded inspection.
/// </summary>
public class RejectionReason : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Name { get; set; } = default!;
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>The document field a standard term is offered for.</summary>
public static class TermKind
{
    public const string Payment = "Payment";
    public const string Delivery = "Delivery";
    public static readonly string[] All = [Payment, Delivery];
}

/// <summary>
/// Master › General › Terms &amp; Conditions: standard payment and delivery terms offered on quotations, proforma invoices and
/// purchase orders. Documents keep a copy of the text.
/// </summary>
public class StandardTerm : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Kind { get; set; } = TermKind.Payment;
    public string Text { get; set; } = default!;
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
