using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface IGeneralMasterService
{
    Task<IReadOnlyList<MachineDto>> MachinesAsync(bool activeOnly, CancellationToken ct);
    Task<MachineDto> SaveMachineAsync(Guid? id, UpsertMachineRequest req, CancellationToken ct);
    Task DeleteMachineAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<RejectionReasonDto>> RejectionReasonsAsync(bool activeOnly, CancellationToken ct);
    Task<RejectionReasonDto> SaveRejectionReasonAsync(Guid? id, UpsertRejectionReasonRequest req, CancellationToken ct);
    Task DeleteRejectionReasonAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<StandardTermDto>> TermsAsync(string? kind, bool activeOnly, CancellationToken ct);
    Task<StandardTermDto> SaveTermAsync(Guid? id, UpsertStandardTermRequest req, CancellationToken ct);
    Task DeleteTermAsync(Guid id, CancellationToken ct);
}

/// <summary>
/// Machine Register, Rejection Reasons and Terms &amp; Conditions (ROADMAP.md Phase 3). Reasons and terms are suggestions:
/// documents copy the text, so these rows can be changed or deleted freely. A save with no id creates.
/// </summary>
public sealed class GeneralMasterService(ErpDbContext db) : IGeneralMasterService
{
    // ---------------------------------------------------------------- Machines
    public async Task<IReadOnlyList<MachineDto>> MachinesAsync(bool activeOnly, CancellationToken ct) =>
        await db.Machines.AsNoTracking().Where(m => !activeOnly || m.IsActive).OrderBy(m => m.Code)
            .Select(m => new MachineDto(m.Id, m.Code, m.Name, m.ProcessId, m.Process == null ? null : m.Process.Code, m.Make, m.Model,
                m.SerialNo, m.Location, m.Capacity, m.InstalledOn, m.Remarks, m.IsActive))
            .ToListAsync(ct);

    public async Task<MachineDto> SaveMachineAsync(Guid? id, UpsertMachineRequest req, CancellationToken ct)
    {
        var m = id is null ? new Machine { Id = Guid.NewGuid() }
            : await db.Machines.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Machine not found.");
        var code = req.Code.Trim().ToUpperInvariant();
        if (await db.Machines.AnyAsync(x => x.Code == code && x.Id != m.Id, ct)) throw new ConflictException($"Machine {code} already exists.");
        if (req.ProcessId is { } pid && pid != m.ProcessId)
        {
            // Tenant-filtered: another organization's process is "not found". A machine keeps a process made inactive later.
            var p = await db.Processes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == pid, ct) ?? throw new NotFoundException("Process not found.");
            if (!p.IsActive) throw new DomainException($"Process {p.Code} is inactive.");
        }
        Apply(m, req);
        if (id is null) db.Machines.Add(m);
        await db.SaveChangesAsync(ct);
        return (await MachinesAsync(false, ct)).Single(x => x.Id == m.Id);
    }

    internal static void Apply(Machine m, UpsertMachineRequest req)
    {
        (m.Code, m.Name, m.ProcessId) = (req.Code.Trim().ToUpperInvariant(), req.Name.Trim(), req.ProcessId);
        (m.Make, m.Model, m.SerialNo) = (Clean(req.Make), Clean(req.Model), Clean(req.SerialNo));
        (m.Location, m.Capacity, m.Remarks) = (Clean(req.Location), Clean(req.Capacity), Clean(req.Remarks));
        (m.InstalledOn, m.IsActive) = (req.InstalledOn, req.IsActive);
    }

    public async Task DeleteMachineAsync(Guid id, CancellationToken ct)
    {
        if (await db.Machines.Where(m => m.Id == id).ExecuteDeleteAsync(ct) == 0) throw new NotFoundException("Machine not found.");
    }

    // ---------------------------------------------------------------- Rejection reasons
    public async Task<IReadOnlyList<RejectionReasonDto>> RejectionReasonsAsync(bool activeOnly, CancellationToken ct) =>
        await db.RejectionReasons.AsNoTracking().Where(r => !activeOnly || r.IsActive).OrderBy(r => r.Name)
            .Select(r => new RejectionReasonDto(r.Id, r.Name, r.IsActive)).ToListAsync(ct);

    public async Task<RejectionReasonDto> SaveRejectionReasonAsync(Guid? id, UpsertRejectionReasonRequest req, CancellationToken ct)
    {
        var r = id is null ? new RejectionReason { Id = Guid.NewGuid() }
            : await db.RejectionReasons.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Rejection reason not found.");
        var name = req.Name.Trim();
        var key = name.ToLower();
        if (await db.RejectionReasons.AnyAsync(x => x.Name.ToLower() == key && x.Id != r.Id, ct))
            throw new ConflictException($"\"{name}\" is already in the list.");
        (r.Name, r.IsActive) = (name, req.IsActive);
        if (id is null) db.RejectionReasons.Add(r);
        await db.SaveChangesAsync(ct);
        return new RejectionReasonDto(r.Id, r.Name, r.IsActive);
    }

    public async Task DeleteRejectionReasonAsync(Guid id, CancellationToken ct)
    {
        if (await db.RejectionReasons.Where(r => r.Id == id).ExecuteDeleteAsync(ct) == 0) throw new NotFoundException("Rejection reason not found.");
    }

    // ---------------------------------------------------------------- Terms & Conditions
    public async Task<IReadOnlyList<StandardTermDto>> TermsAsync(string? kind, bool activeOnly, CancellationToken ct) =>
        await db.StandardTerms.AsNoTracking().Where(t => (!activeOnly || t.IsActive) && (string.IsNullOrEmpty(kind) || t.Kind == kind))
            .OrderByDescending(t => t.Kind).ThenBy(t => t.Text)
            .Select(t => new StandardTermDto(t.Id, t.Kind, t.Text, t.IsActive)).ToListAsync(ct);

    public async Task<StandardTermDto> SaveTermAsync(Guid? id, UpsertStandardTermRequest req, CancellationToken ct)
    {
        if (!TermKind.All.Contains(req.Kind)) throw new DomainException($"Kind must be one of {string.Join(", ", TermKind.All)}.");
        var t = id is null ? new StandardTerm { Id = Guid.NewGuid() }
            : await db.StandardTerms.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Term not found.");
        var text = req.Text.Trim();
        var key = text.ToLower();
        if (await db.StandardTerms.AnyAsync(x => x.Kind == req.Kind && x.Text.ToLower() == key && x.Id != t.Id, ct))
            throw new ConflictException($"This {req.Kind.ToLowerInvariant()} term is already in the list.");
        (t.Kind, t.Text, t.IsActive) = (req.Kind, text, req.IsActive);
        if (id is null) db.StandardTerms.Add(t);
        await db.SaveChangesAsync(ct);
        return new StandardTermDto(t.Id, t.Kind, t.Text, t.IsActive);
    }

    public async Task DeleteTermAsync(Guid id, CancellationToken ct)
    {
        if (await db.StandardTerms.Where(t => t.Id == id).ExecuteDeleteAsync(ct) == 0) throw new NotFoundException("Term not found.");
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
