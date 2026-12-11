using System.ComponentModel.DataAnnotations;

namespace Erp.Api.Contracts;

// ---------- Materials and Processes (Master › Engineering) ----------
/// <param name="Density">g/cm³, e.g. 7.85 for steel.</param>
public record UpsertMaterialRequest([Required, MaxLength(30)] string Code, [Required, MaxLength(100)] string Name,
    [MaxLength(100)] string? Specification, [Range(0.0001, 100)] decimal? Density, bool IsActive = true);
/// <param name="ItemCount">Items made of this material.</param>
public record MaterialDto(Guid Id, string Code, string Name, string? Specification, decimal? Density, bool IsActive, int ItemCount);

/// <param name="Kind">In-house or Subcontract.</param>
/// <param name="HourlyRate">₹ per hour, for costing.</param>
public record UpsertProcessRequest([Required, MaxLength(20)] string Code, [Required, MaxLength(100)] string Name,
    [Required, MaxLength(20)] string Kind, [Range(0, 1_000_000)] decimal HourlyRate, [MaxLength(300)] string? Description, bool IsActive = true);
/// <param name="BomCount">Bills of materials whose routing uses the process.</param>
public record ProcessDto(Guid Id, string Code, string Name, string Kind, decimal HourlyRate, string? Description, bool IsActive, int BomCount);
