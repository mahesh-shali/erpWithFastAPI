using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Erp.Api.Services;

public interface IBomService
{
    Task<PagedResult<BomSummaryDto>> ListAsync(string? status, Guid? productId, string? search, int page, int pageSize, CancellationToken ct);
    Task<BomDto> GetAsync(Guid id, CancellationToken ct);
    Task<BomDto> CreateAsync(UpsertBomRequest req, CancellationToken ct);
    Task<BomDto> UpdateAsync(Guid id, UpsertBomRequest req, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<BomDto> ActivateAsync(Guid id, CancellationToken ct);
    Task<BomDto> ObsoleteAsync(Guid id, CancellationToken ct);
    /// <summary>A new draft revision copied from this one.</summary>
    Task<BomDto> ReviseAsync(Guid id, CancellationToken ct);
    Task<BomRequirementDto> RequirementsAsync(Guid productId, int quantity, CancellationToken ct);
}

/// <summary>Bills of materials (ROADMAP.md Phase 3); see <see cref="Bom"/>.</summary>
public sealed class BomService(ErpDbContext db, ITenantContext tenant, TimeProvider clock) : IBomService
{
    /// <summary>How deep sub-assemblies may nest; deeper trees are refused rather than walked forever.</summary>
    private const int MaxDepth = 25;

    public async Task<PagedResult<BomSummaryDto>> ListAsync(string? status, Guid? productId, string? search, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.Boms.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(b => b.Status == status);
        if (productId is not null) q = q.Where(b => b.ProductId == productId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = $"%{search.Trim()}%";
            q = q.Where(b => EF.Functions.ILike(b.Product!.Sku, like) || EF.Functions.ILike(b.Product.Name, like));
        }
        var total = await q.LongCountAsync(ct);
        var rows = await q.OrderBy(b => b.Product!.Name).ThenByDescending(b => b.Revision).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(b => new
            {
                b.Id, b.ProductId, b.Product!.Sku, b.Product.Name, b.Product.ItemType, b.Revision, b.Status, b.OutputQuantity, b.CreatedAt,
                Lines = b.Lines.Select(l => new { l.Quantity, l.ScrapPercent, l.Product!.StandardCost }).ToList(),
                Ops = b.Operations.Select(o => new { o.SetupMinutes, o.CycleMinutes, o.Process!.HourlyRate }).ToList(),
            })
            .ToListAsync(ct);
        var items = rows.Select(r =>
        {
            var material = r.Lines.Sum(l => LineAmount(l.Quantity, l.ScrapPercent, l.StandardCost));
            var process = r.Ops.Sum(o => OperationCost(o.SetupMinutes, o.CycleMinutes, r.OutputQuantity, o.HourlyRate));
            return new BomSummaryDto(r.Id, r.ProductId, r.Sku, r.Name, r.ItemType, r.Revision, r.Status, r.OutputQuantity, r.Lines.Count,
                r.Ops.Count, Money.R2((material + process) / r.OutputQuantity), r.CreatedAt);
        }).ToList();
        return new PagedResult<BomSummaryDto>(items, page, pageSize, total);
    }

    public async Task<BomDto> GetAsync(Guid id, CancellationToken ct)
    {
        var b = await db.Boms.AsNoTracking().Include(x => x.Product!).ThenInclude(p => p.Uom)
            .Include(x => x.Lines.OrderBy(l => l.LineNo)).ThenInclude(l => l.Product!).ThenInclude(p => p.Uom)
            .Include(x => x.Operations.OrderBy(o => o.Sequence)).ThenInclude(o => o.Process)
            .AsSplitQuery().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Bill of materials not found.");
        var componentIds = b.Lines.Select(l => l.ProductId).ToList();
        var subBoms = await db.Boms.AsNoTracking().Where(x => componentIds.Contains(x.ProductId) && x.Status == BomStatus.Active)
            .ToDictionaryAsync(x => x.ProductId, x => x.Id, ct);
        var revisions = await db.Boms.AsNoTracking().Where(x => x.ProductId == b.ProductId).OrderByDescending(x => x.Revision)
            .Select(x => new BomRevisionDto(x.Id, x.Revision, x.Status)).ToListAsync(ct);
        var createdBy = await db.Users.AsNoTracking().Where(u => u.Id == b.CreatedByUserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);

        var lines = b.Lines.OrderBy(l => l.LineNo).Select(l => new BomLineDto(l.LineNo, l.ProductId, l.Product!.Sku, l.Product.Name, l.Product.Uom?.Code,
            l.Product.ItemType, l.Quantity, l.ScrapPercent, l.Remarks, l.Product.StandardCost, LineAmount(l.Quantity, l.ScrapPercent, l.Product.StandardCost),
            subBoms.TryGetValue(l.ProductId, out var sub) ? sub : null)).ToList();
        var ops = b.Operations.OrderBy(o => o.Sequence).Select(o => new BomOperationDto(o.Sequence, o.ProcessId, o.Process!.Code, o.Process.Name,
            o.Process.Kind, o.Process.HourlyRate, o.SetupMinutes, o.CycleMinutes, o.Remarks,
            OperationCost(o.SetupMinutes, o.CycleMinutes, b.OutputQuantity, o.Process.HourlyRate))).ToList();
        var material = lines.Sum(l => l.Amount);
        var process = ops.Sum(o => o.Cost);
        var cost = new BomCostDto(material, process, material + process, Money.R2((material + process) / b.OutputQuantity));
        return new BomDto(b.Id, b.ProductId, b.Product!.Sku, b.Product.Name, b.Product.Uom?.Code, b.Product.ItemType, b.Revision, b.Status,
            b.OutputQuantity, b.Remarks, createdBy, b.CreatedAt, b.ActivatedAt, b.ObsoletedAt, lines, ops, cost, revisions);
    }

    public async Task<BomDto> CreateAsync(UpsertBomRequest req, CancellationToken ct)
    {
        await ValidateAsync(req, ct);
        var draft = await db.Boms.AsNoTracking().Where(x => x.ProductId == req.ProductId && x.Status == BomStatus.Draft)
            .Select(x => (int?)x.Revision).FirstOrDefaultAsync(ct);
        if (draft is not null) throw new DomainException($"Revision {draft} of this item is already a draft: change that one.");
        var id = await Unique(() => db.InTransactionAsync(async () =>
        {
            var b = new Bom
            {
                Id = Guid.NewGuid(), ProductId = req.ProductId, CreatedByUserId = tenant.UserId, Status = BomStatus.Draft,
                Revision = await NextRevisionAsync(req.ProductId, ct),
            };
            Apply(b, req);
            db.Boms.Add(b);
            await db.SaveChangesAsync(ct);
            return b.Id;
        }, ct), "Another revision of this item was saved at the same time; try again.");
        return await GetAsync(id, ct);
    }

    public async Task<BomDto> UpdateAsync(Guid id, UpsertBomRequest req, CancellationToken ct)
    {
        await ValidateAsync(req, ct);
        await db.InTransactionAsync(async () =>
        {
            var b = await db.LockAsync<Bom>("boms", id, "Bill of materials not found.", ct);
            if (b.Status != BomStatus.Draft) throw new DomainException($"Revision {b.Revision} is {b.Status.ToLowerInvariant()}: make a new revision to change it.");
            if (b.ProductId != req.ProductId) throw new DomainException("A bill of materials stays with its item; make one for the other item instead.");
            await db.BomLines.Where(l => l.BomId == id).ExecuteDeleteAsync(ct);
            await db.BomOperations.Where(o => o.BomId == id).ExecuteDeleteAsync(ct);
            Apply(b, req);
            foreach (var l in b.Lines) { l.BomId = id; db.BomLines.Add(l); }
            foreach (var o in b.Operations) { o.BomId = id; db.BomOperations.Add(o); }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct) =>
        await db.InTransactionAsync(async () =>
        {
            var b = await db.LockAsync<Bom>("boms", id, "Bill of materials not found.", ct);
            if (b.Status != BomStatus.Draft) throw new DomainException("Only a draft revision can be deleted; make an active one obsolete instead.");
            db.Boms.Remove(b);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    /// <summary>The draft becomes the item's BOM; the revision that was active becomes obsolete.</summary>
    public async Task<BomDto> ActivateAsync(Guid id, CancellationToken ct)
    {
        await Unique(() => db.InTransactionAsync(async () =>
        {
            var b = await db.LockAsync<Bom>("boms", id, "Bill of materials not found.", ct);
            if (b.Status != BomStatus.Draft) throw new DomainException($"Revision {b.Revision} is already {b.Status.ToLowerInvariant()}.");
            var components = await db.BomLines.Where(l => l.BomId == id).Select(l => l.ProductId).ToListAsync(ct);
            if (components.Count == 0) throw new DomainException("Add at least one component.");
            await CheckNoCycleAsync(b.ProductId, components, ct);
            var now = clock.GetUtcNow().UtcDateTime;
            var current = await db.Boms.FirstOrDefaultAsync(x => x.ProductId == b.ProductId && x.Status == BomStatus.Active, ct);
            if (current is not null)
            {
                current.Status = BomStatus.Obsolete;
                current.ObsoletedAt = now;
                await db.SaveChangesAsync(ct);
            }
            b.Status = BomStatus.Active;
            b.ActivatedAt = now;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct), "Another revision of this item was activated at the same time; reload and try again.");
        return await GetAsync(id, ct);
    }

    public async Task<BomDto> ObsoleteAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var b = await db.LockAsync<Bom>("boms", id, "Bill of materials not found.", ct);
            if (b.Status != BomStatus.Active) throw new DomainException("Only the active revision can be made obsolete.");
            b.Status = BomStatus.Obsolete;
            b.ObsoletedAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<BomDto> ReviseAsync(Guid id, CancellationToken ct)
    {
        var source = await db.Boms.AsNoTracking().Include(x => x.Lines).Include(x => x.Operations).AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Bill of materials not found.");
        var draft = await db.Boms.AsNoTracking().Where(x => x.ProductId == source.ProductId && x.Status == BomStatus.Draft)
            .Select(x => (int?)x.Revision).FirstOrDefaultAsync(ct);
        if (draft is not null) throw new DomainException($"Revision {draft} of this item is already a draft: change that one.");
        var newId = await Unique(() => db.InTransactionAsync(async () =>
        {
            var b = new Bom
            {
                Id = Guid.NewGuid(), ProductId = source.ProductId, CreatedByUserId = tenant.UserId, Status = BomStatus.Draft,
                Revision = await NextRevisionAsync(source.ProductId, ct), OutputQuantity = source.OutputQuantity, Remarks = source.Remarks,
                Lines = source.Lines.OrderBy(l => l.LineNo).Select(l => new BomLine
                {
                    LineNo = l.LineNo, ProductId = l.ProductId, Quantity = l.Quantity, ScrapPercent = l.ScrapPercent, Remarks = l.Remarks,
                }).ToList(),
                Operations = source.Operations.OrderBy(o => o.Sequence).Select(o => new BomOperation
                {
                    Sequence = o.Sequence, ProcessId = o.ProcessId, SetupMinutes = o.SetupMinutes, CycleMinutes = o.CycleMinutes, Remarks = o.Remarks,
                }).ToList(),
            };
            db.Boms.Add(b);
            await db.SaveChangesAsync(ct);
            return b.Id;
        }, ct), "Another revision of this item was saved at the same time; try again.");
        return await GetAsync(newId, ct);
    }

    public async Task<BomRequirementDto> RequirementsAsync(Guid productId, int quantity, CancellationToken ct)
    {
        if (quantity < 1) throw new DomainException("The quantity must be at least 1.");
        var b = await db.Boms.AsNoTracking().Include(x => x.Lines.OrderBy(l => l.LineNo)).ThenInclude(l => l.Product)
            .FirstOrDefaultAsync(x => x.ProductId == productId && x.Status == BomStatus.Active, ct)
            ?? throw new NotFoundException("This item has no active bill of materials.");
        var lines = b.Lines.OrderBy(l => l.LineNo).Select(l =>
        {
            var exact = Math.Round(l.Quantity * (1 + l.ScrapPercent / 100) * quantity / b.OutputQuantity, 4);
            return new BomRequirementLine(l.ProductId, l.Product!.Sku, l.Product.Name, exact, (int)Math.Ceiling(exact));
        }).ToList();
        return new BomRequirementDto(b.Id, b.Revision, quantity, lines);
    }

    // ---------------------------------------------------------------- helpers
    public static decimal LineAmount(decimal qty, decimal scrapPercent, decimal standardCost) => Money.R2(qty * (1 + scrapPercent / 100) * standardCost);

    public static decimal OperationCost(decimal setupMinutes, decimal cycleMinutes, decimal outputQty, decimal hourlyRate) =>
        Money.R2((setupMinutes + cycleMinutes * outputQty) * hourlyRate / 60);

    private async Task<int> NextRevisionAsync(Guid productId, CancellationToken ct) =>
        (await db.Boms.Where(b => b.ProductId == productId).MaxAsync(b => (int?)b.Revision, ct) ?? 0) + 1;

    private static void Apply(Bom b, UpsertBomRequest req)
    {
        b.OutputQuantity = req.OutputQuantity ?? 1;
        b.Remarks = string.IsNullOrWhiteSpace(req.Remarks) ? null : req.Remarks.Trim();
        b.Lines = req.Lines.Select((l, i) => new BomLine
        {
            LineNo = i + 1, ProductId = l.ProductId, Quantity = l.Quantity, ScrapPercent = l.ScrapPercent,
            Remarks = string.IsNullOrWhiteSpace(l.Remarks) ? null : l.Remarks.Trim(),
        }).ToList();
        b.Operations = (req.Operations ?? []).Select(o => new BomOperation
        {
            Sequence = o.Sequence, ProcessId = o.ProcessId, SetupMinutes = o.SetupMinutes, CycleMinutes = o.CycleMinutes,
            Remarks = string.IsNullOrWhiteSpace(o.Remarks) ? null : o.Remarks.Trim(),
        }).ToList();
    }

    private async Task ValidateAsync(UpsertBomRequest req, CancellationToken ct)
    {
        var item = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == req.ProductId, ct) ?? throw new NotFoundException("Item not found.");
        if (item.ItemType is not (ItemType.FinishedGood or ItemType.SemiFinished))
            throw new DomainException($"{item.Sku} is a {item.ItemType.ToLowerInvariant()}: bills of materials are for finished or semi-finished items.");
        if (req.Lines.Count == 0) throw new DomainException("Add at least one component.");
        if (req.Lines.GroupBy(l => l.ProductId).Any(g => g.Count() > 1)) throw new DomainException("Each component can appear only once; add up its quantity.");
        if (req.Lines.Any(l => l.ProductId == req.ProductId)) throw new DomainException($"{item.Sku} can't be a component of itself.");
        var ids = req.Lines.Select(l => l.ProductId).ToList();
        var components = await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id)).Select(p => new { p.Id, p.Sku, p.IsActive }).ToListAsync(ct);
        if (components.Count != ids.Count) throw new DomainException("A component doesn't exist.");
        if (components.FirstOrDefault(c => !c.IsActive) is { } inactive) throw new DomainException($"{inactive.Sku} is inactive and can't be a component.");
        var ops = req.Operations ?? [];
        if (ops.GroupBy(o => o.Sequence).Any(g => g.Count() > 1)) throw new DomainException("Each step of the routing needs its own sequence number.");
        var processIds = ops.Select(o => o.ProcessId).Distinct().ToList();
        var processes = await db.Processes.AsNoTracking().Where(p => processIds.Contains(p.Id)).Select(p => new { p.Code, p.IsActive }).ToListAsync(ct);
        if (processes.Count != processIds.Count) throw new DomainException("A process doesn't exist.");
        if (processes.FirstOrDefault(p => !p.IsActive) is { } off) throw new DomainException($"Process {off.Code} is inactive.");
        await CheckNoCycleAsync(req.ProductId, ids, ct);
    }

    /// <summary>
    /// Walks down the components' active BOMs (sub-assemblies) and refuses if <paramref name="parent"/> turns up: an item
    /// can't be made, directly or through its sub-assemblies, from itself.
    /// </summary>
    private async Task CheckNoCycleAsync(Guid parent, IReadOnlyCollection<Guid> components, CancellationToken ct)
    {
        var seen = new HashSet<Guid>(components);
        var frontier = components.ToList();
        for (var depth = 0; frontier.Count > 0; depth++)
        {
            if (depth >= MaxDepth) throw new DomainException($"Sub-assemblies nest more than {MaxDepth} levels deep.");
            var below = await db.BomLines.AsNoTracking()
                .Where(l => db.Boms.Any(b => b.Id == l.BomId && b.Status == BomStatus.Active && frontier.Contains(b.ProductId)))
                .Select(l => l.ProductId).Distinct().ToListAsync(ct);
            if (below.Contains(parent))
            {
                var sku = await db.Products.Where(p => p.Id == parent).Select(p => p.Sku).FirstAsync(ct);
                throw new DomainException($"A component is made (through its sub-assemblies) from {sku} itself.");
            }
            frontier = below.Where(seen.Add).ToList();
        }
    }

    private static async Task<T> Unique<T>(Func<Task<T>> work, string message)
    {
        try { return await work(); }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new ConflictException(message);
        }
    }
}
