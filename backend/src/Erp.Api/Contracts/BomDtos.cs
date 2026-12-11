using System.ComponentModel.DataAnnotations;

namespace Erp.Api.Contracts;

// ---------- Bill of Materials (Production › Engineering) ----------
public record BomLineRequest([Required] Guid ProductId, [Range(0.0001, 1_000_000)] decimal Quantity, [Range(0, 99.99)] decimal ScrapPercent = 0,
    [MaxLength(200)] string? Remarks = null);
public record BomOperationRequest([Range(1, 9999)] int Sequence, [Required] Guid ProcessId, [Range(0, 100_000)] decimal SetupMinutes,
    [Range(0, 100_000)] decimal CycleMinutes, [MaxLength(200)] string? Remarks = null);
/// <param name="ProductId">The finished or semi-finished item; fixed once the BOM exists.</param>
/// <param name="OutputQuantity">The quantity of the item the components and times are for (default 1).</param>
public record UpsertBomRequest([Required] Guid ProductId, [Range(0.0001, 1_000_000)] decimal? OutputQuantity, [MaxLength(500)] string? Remarks,
    [Required] List<BomLineRequest> Lines, List<BomOperationRequest>? Operations = null);

/// <summary>Estimated at the components' standard cost and the processes' hourly rates, for one batch of OutputQuantity.</summary>
public record BomCostDto(decimal MaterialCost, decimal ProcessCost, decimal Total, decimal PerUnit);
public record BomSummaryDto(Guid Id, Guid ProductId, string Sku, string ProductName, string ItemType, int Revision, string Status,
    decimal OutputQuantity, int Components, int Operations, decimal CostPerUnit, DateTime CreatedAt);
/// <param name="Amount">Quantity × (1 + scrap %) × standard cost.</param>
/// <param name="SubAssemblyBomId">The component's own active BOM, if it is made in-house.</param>
public record BomLineDto(int LineNo, Guid ProductId, string Sku, string Name, string? Uom, string ItemType, decimal Quantity, decimal ScrapPercent,
    string? Remarks, decimal StandardCost, decimal Amount, Guid? SubAssemblyBomId);
/// <param name="Cost">(set-up + cycle × output quantity) minutes × hourly rate / 60.</param>
public record BomOperationDto(int Sequence, Guid ProcessId, string ProcessCode, string ProcessName, string Kind, decimal HourlyRate,
    decimal SetupMinutes, decimal CycleMinutes, string? Remarks, decimal Cost);
public record BomRevisionDto(Guid Id, int Revision, string Status);
public record BomDto(Guid Id, Guid ProductId, string Sku, string ProductName, string? Uom, string ItemType, int Revision, string Status,
    decimal OutputQuantity, string? Remarks, string? CreatedBy, DateTime CreatedAt, DateTime? ActivatedAt, DateTime? ObsoletedAt,
    IReadOnlyList<BomLineDto> Lines, IReadOnlyList<BomOperationDto> Operations, BomCostDto Cost, IReadOnlyList<BomRevisionDto> Revisions);

/// <summary>What a work order for <paramref name="Quantity"/> of the item needs, from its active BOM (rounded up to whole units).</summary>
public record BomRequirementDto(Guid BomId, int Revision, int Quantity, IReadOnlyList<BomRequirementLine> Lines);
public record BomRequirementLine(Guid ProductId, string Sku, string Name, decimal Exact, int Quantity);
