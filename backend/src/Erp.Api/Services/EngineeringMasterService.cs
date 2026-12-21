using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;

namespace Erp.Api.Services;

public interface IEngineeringMasterService
{
    Task<IReadOnlyList<MaterialDto>> MaterialsAsync(bool activeOnly, CancellationToken ct);
    Task<MaterialDto> CreateMaterialAsync(UpsertMaterialRequest req, CancellationToken ct);
    Task<MaterialDto> UpdateMaterialAsync(Guid id, UpsertMaterialRequest req, CancellationToken ct);
    Task DeleteMaterialAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<ProcessDto>> ProcessesAsync(bool activeOnly, CancellationToken ct);
    Task<ProcessDto> CreateProcessAsync(UpsertProcessRequest req, CancellationToken ct);
    Task<ProcessDto> UpdateProcessAsync(Guid id, UpsertProcessRequest req, CancellationToken ct);
    Task DeleteProcessAsync(Guid id, CancellationToken ct);
}

/// <summary>
/// Master › Engineering › Materials and Processes (ROADMAP.md Phase 3). Codes are stored upper-case and are unique per
/// organization; items point at a material by id, so renaming one changes nothing else (but the cached item lists show its
/// code, so they are invalidated).
/// </summary>
public sealed class EngineeringMasterService(ErpDbContext db, IDistributedCache cache, ITenantContext tenant) : IEngineeringMasterService
{
    // ---------------------------------------------------------------- Materials
    public async Task<IReadOnlyList<MaterialDto>> MaterialsAsync(bool activeOnly, CancellationToken ct) =>
        await db.Materials.AsNoTracking().Where(m => !activeOnly || m.IsActive).OrderBy(m => m.Code)
            .Select(m => new MaterialDto(m.Id, m.Code, m.Name, m.Specification, m.Density, m.IsActive, db.Products.Count(p => p.MaterialId == m.Id)))
            .ToListAsync(ct);

    private async Task<MaterialDto> MaterialAsync(Guid id, CancellationToken ct) =>
        (await MaterialsAsync(false, ct)).FirstOrDefault(m => m.Id == id) ?? throw new NotFoundException("Material not found.");

    public async Task<MaterialDto> CreateMaterialAsync(UpsertMaterialRequest req, CancellationToken ct)
    {
        var code = Code(req.Code);
        if (await db.Materials.AnyAsync(m => m.Code == code, ct)) throw new ConflictException($"Material {code} already exists.");
        var m = new Material { Id = Guid.NewGuid(), Code = code };
        Apply(m, req);
        db.Materials.Add(m);
        await db.SaveChangesAsync(ct);
        return await MaterialAsync(m.Id, ct);
    }

    public async Task<MaterialDto> UpdateMaterialAsync(Guid id, UpsertMaterialRequest req, CancellationToken ct)
    {
        var m = await db.Materials.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Material not found.");
        var code = Code(req.Code);
        if (code != m.Code && await db.Materials.AnyAsync(x => x.Code == code && x.Id != id, ct))
            throw new ConflictException($"Material {code} already exists.");
        var recoded = code != m.Code;
        m.Code = code;
        Apply(m, req);
        await db.SaveChangesAsync(ct);
        if (recoded) await ProductService.InvalidateCacheAsync(cache, tenant.OrganizationId, ct);
        return await MaterialAsync(id, ct);
    }

    public async Task DeleteMaterialAsync(Guid id, CancellationToken ct)
    {
        var m = await db.Materials.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Material not found.");
        var used = await db.Products.CountAsync(p => p.MaterialId == id, ct);
        if (used > 0) throw new ConflictException($"{used} item(s) are made of {m.Code}: change them first or make it inactive.");
        db.Materials.Remove(m);
        await db.SaveChangesAsync(ct);
    }

    internal static void Apply(Material m, UpsertMaterialRequest req)
    {
        m.Name = req.Name.Trim();
        m.Specification = Clean(req.Specification);
        m.Density = req.Density;
        m.IsActive = req.IsActive;
    }

    // ---------------------------------------------------------------- Processes
    public async Task<IReadOnlyList<ProcessDto>> ProcessesAsync(bool activeOnly, CancellationToken ct) =>
        await db.Processes.AsNoTracking().Where(p => !activeOnly || p.IsActive).OrderBy(p => p.Code)
            .Select(p => new ProcessDto(p.Id, p.Code, p.Name, p.Kind, p.HourlyRate, p.Description, p.IsActive,
                db.BomOperations.Where(o => o.ProcessId == p.Id).Select(o => o.BomId).Distinct().Count()))
            .ToListAsync(ct);

    private async Task<ProcessDto> ProcessAsync(Guid id, CancellationToken ct) =>
        (await ProcessesAsync(false, ct)).FirstOrDefault(p => p.Id == id) ?? throw new NotFoundException("Process not found.");

    public async Task<ProcessDto> CreateProcessAsync(UpsertProcessRequest req, CancellationToken ct)
    {
        var code = Code(req.Code);
        if (await db.Processes.AnyAsync(p => p.Code == code, ct)) throw new ConflictException($"Process {code} already exists.");
        var p = new ManufacturingProcess { Id = Guid.NewGuid(), Code = code };
        Apply(p, req);
        db.Processes.Add(p);
        await db.SaveChangesAsync(ct);
        return await ProcessAsync(p.Id, ct);
    }

    public async Task<ProcessDto> UpdateProcessAsync(Guid id, UpsertProcessRequest req, CancellationToken ct)
    {
        var p = await db.Processes.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Process not found.");
        var code = Code(req.Code);
        if (code != p.Code && await db.Processes.AnyAsync(x => x.Code == code && x.Id != id, ct))
            throw new ConflictException($"Process {code} already exists.");
        p.Code = code;
        Apply(p, req);
        await db.SaveChangesAsync(ct);
        return await ProcessAsync(id, ct);
    }

    public async Task DeleteProcessAsync(Guid id, CancellationToken ct)
    {
        var p = await db.Processes.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Process not found.");
        var used = await db.BomOperations.Where(o => o.ProcessId == id).Select(o => o.BomId).Distinct().CountAsync(ct);
        if (used > 0) throw new ConflictException($"{p.Code} is on {used} bill(s) of materials: take it off them or make it inactive.");
        var machines = await db.Machines.CountAsync(m => m.ProcessId == id, ct);
        if (machines > 0) throw new ConflictException($"{p.Code} is done by {machines} machine(s): change them first or make it inactive.");
        db.Processes.Remove(p);
        await db.SaveChangesAsync(ct);
    }

    internal static void Apply(ManufacturingProcess p, UpsertProcessRequest req)
    {
        if (!ProcessKind.All.Contains(req.Kind)) throw new DomainException($"Kind must be one of {string.Join(", ", ProcessKind.All)}.");
        p.Name = req.Name.Trim();
        p.Kind = req.Kind;
        p.HourlyRate = Money.R2(req.HourlyRate);
        p.Description = Clean(req.Description);
        p.IsActive = req.IsActive;
    }

    private static string Code(string code) => code.Trim().ToUpperInvariant();
    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
