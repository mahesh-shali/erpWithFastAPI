using System.ComponentModel.DataAnnotations;

namespace Erp.Api.Contracts;

// ---------- Machine Register (Maintenance › Machines) ----------
public record UpsertMachineRequest([Required, MaxLength(30)] string Code, [Required, MaxLength(100)] string Name, Guid? ProcessId = null,
    [MaxLength(100)] string? Make = null, [MaxLength(100)] string? Model = null, [MaxLength(100)] string? SerialNo = null,
    [MaxLength(100)] string? Location = null, [MaxLength(100)] string? Capacity = null, DateOnly? InstalledOn = null,
    [MaxLength(500)] string? Remarks = null, bool IsActive = true);
/// <param name="Process">Code of the process it does.</param>
public record MachineDto(Guid Id, string Code, string Name, Guid? ProcessId, string? Process, string? Make, string? Model,
    string? SerialNo, string? Location, string? Capacity, DateOnly? InstalledOn, string? Remarks, bool IsActive);

// ---------- Rejection Reasons and Terms & Conditions (Master › General) ----------
public record UpsertRejectionReasonRequest([Required, MaxLength(200)] string Name, bool IsActive = true);
public record RejectionReasonDto(Guid Id, string Name, bool IsActive);

/// <param name="Kind">Payment or Delivery: the document field the term is offered for.</param>
public record UpsertStandardTermRequest([Required, MaxLength(20)] string Kind, [Required, MaxLength(200)] string Text, bool IsActive = true);
public record StandardTermDto(Guid Id, string Kind, string Text, bool IsActive);
