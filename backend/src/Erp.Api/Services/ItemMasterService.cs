using System.Text.RegularExpressions;
using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;

namespace Erp.Api.Services;

public interface IItemMasterService
{
    Task<IReadOnlyList<ItemCategoryDto>> CategoriesAsync(bool activeOnly, CancellationToken ct);
    Task<ItemCategoryDto> CreateCategoryAsync(UpsertItemCategoryRequest req, CancellationToken ct);
    Task<ItemCategoryDto> UpdateCategoryAsync(Guid id, UpsertItemCategoryRequest req, CancellationToken ct);
    Task DeleteCategoryAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<HsnCodeDto>> HsnCodesAsync(bool activeOnly, string? search, CancellationToken ct);
    Task<HsnCodeDto> CreateHsnCodeAsync(UpsertHsnCodeRequest req, CancellationToken ct);
    Task<HsnCodeDto> UpdateHsnCodeAsync(Guid id, UpsertHsnCodeRequest req, CancellationToken ct);
    Task DeleteHsnCodeAsync(Guid id, CancellationToken ct);
}

/// <summary>
/// Master › Inventory › Categories and HSN / SAC codes (ROADMAP.md Phase 3). Items keep both as text (<c>products.category</c>,
/// <c>products.hsn_code</c>), so a rename here is written through to the items in the same transaction, and the item list
/// cache is invalidated.
/// </summary>
public sealed class ItemMasterService(ErpDbContext db, IDistributedCache cache, ITenantContext tenant) : IItemMasterService
{
    // ---------------------------------------------------------------- Categories
    public async Task<IReadOnlyList<ItemCategoryDto>> CategoriesAsync(bool activeOnly, CancellationToken ct) =>
        await db.ItemCategories.AsNoTracking().Where(c => !activeOnly || c.IsActive).OrderBy(c => c.Name)
            .Select(c => new ItemCategoryDto(c.Id, c.Name, c.Description, c.IsActive, db.Products.Count(p => p.Category == c.Name)))
            .ToListAsync(ct);

    private async Task<ItemCategoryDto> CategoryAsync(Guid id, CancellationToken ct) =>
        (await CategoriesAsync(false, ct)).FirstOrDefault(c => c.Id == id) ?? throw new NotFoundException("Category not found.");

    public async Task<ItemCategoryDto> CreateCategoryAsync(UpsertItemCategoryRequest req, CancellationToken ct)
    {
        var name = req.Name.Trim();
        await RequireUniqueCategoryAsync(name, null, ct);
        var c = new ItemCategory { Id = Guid.NewGuid(), Name = name, Description = Clean(req.Description), IsActive = req.IsActive };
        db.ItemCategories.Add(c);
        await db.SaveChangesAsync(ct);
        return await CategoryAsync(c.Id, ct);
    }

    /// <summary>A new name is written to every item that had the old one.</summary>
    public async Task<ItemCategoryDto> UpdateCategoryAsync(Guid id, UpsertItemCategoryRequest req, CancellationToken ct)
    {
        var name = req.Name.Trim();
        var renamed = await db.InTransactionAsync(async () =>
        {
            var c = await db.LockAsync<ItemCategory>("item_categories", id, "Category not found.", ct);
            var old = c.Name;
            if (name != old) await RequireUniqueCategoryAsync(name, id, ct);
            c.Name = name;
            c.Description = Clean(req.Description);
            c.IsActive = req.IsActive;
            await db.SaveChangesAsync(ct);
            if (name == old) return false;
            await db.Products.Where(p => p.Category == old).ExecuteUpdateAsync(s => s.SetProperty(p => p.Category, name), ct);
            return true;
        }, ct);
        if (renamed) await ProductService.InvalidateCacheAsync(cache, tenant.OrganizationId, ct);
        return await CategoryAsync(id, ct);
    }

    public async Task DeleteCategoryAsync(Guid id, CancellationToken ct)
    {
        var c = await db.ItemCategories.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Category not found.");
        var used = await db.Products.CountAsync(p => p.Category == c.Name, ct);
        if (used > 0) throw new ConflictException($"{used} item(s) are in {c.Name}: move them to another category or make it inactive.");
        db.ItemCategories.Remove(c);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Names are unique ignoring case ("Castings" and "castings" are one category).</summary>
    private async Task RequireUniqueCategoryAsync(string name, Guid? self, CancellationToken ct)
    {
        var lower = name.ToLowerInvariant();
        if (await db.ItemCategories.AnyAsync(c => c.Name.ToLower() == lower && c.Id != self, ct))
            throw new ConflictException($"Category {name} already exists.");
    }

    // ---------------------------------------------------------------- HSN / SAC
    public async Task<IReadOnlyList<HsnCodeDto>> HsnCodesAsync(bool activeOnly, string? search, CancellationToken ct)
    {
        var q = db.HsnCodes.AsNoTracking().Where(h => !activeOnly || h.IsActive);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = $"%{search.Trim()}%";
            q = q.Where(h => EF.Functions.ILike(h.Code, like) || EF.Functions.ILike(h.Description!, like));
        }
        return await q.OrderBy(h => h.Code)
            .Select(h => new HsnCodeDto(h.Id, h.Code, h.Kind, h.Description, h.TaxRate, h.IsActive, db.Products.Count(p => p.HsnCode == h.Code)))
            .ToListAsync(ct);
    }

    private async Task<HsnCodeDto> HsnAsync(Guid id, CancellationToken ct) =>
        (await HsnCodesAsync(false, null, ct)).FirstOrDefault(h => h.Id == id) ?? throw new NotFoundException("HSN / SAC code not found.");

    public async Task<HsnCodeDto> CreateHsnCodeAsync(UpsertHsnCodeRequest req, CancellationToken ct)
    {
        var code = req.Code.Trim();
        if (await db.HsnCodes.AnyAsync(h => h.Code == code, ct)) throw new ConflictException($"Code {code} already exists.");
        var h = new HsnCode { Id = Guid.NewGuid() };
        Apply(h, req);
        db.HsnCodes.Add(h);
        await db.SaveChangesAsync(ct);
        return await HsnAsync(h.Id, ct);
    }

    /// <summary>A new code is written to the items that had the old one; <c>ApplyToItems</c> also sets their GST %.</summary>
    public async Task<HsnCodeDto> UpdateHsnCodeAsync(Guid id, UpsertHsnCodeRequest req, CancellationToken ct)
    {
        var code = req.Code.Trim();
        var itemsChanged = await db.InTransactionAsync(async () =>
        {
            var h = await db.LockAsync<HsnCode>("hsn_codes", id, "HSN / SAC code not found.", ct);
            var old = h.Code;
            if (code != old && await db.HsnCodes.AnyAsync(x => x.Code == code && x.Id != id, ct))
                throw new ConflictException($"Code {code} already exists.");
            Apply(h, req);
            await db.SaveChangesAsync(ct);
            var changed = 0;
            if (code != old)
                changed += await db.Products.Where(p => p.HsnCode == old).ExecuteUpdateAsync(s => s.SetProperty(p => p.HsnCode, code), ct);
            if (req.ApplyToItems)
                changed += await db.Products.Where(p => p.HsnCode == code && p.TaxRate != req.TaxRate)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.TaxRate, req.TaxRate), ct);
            return changed > 0;
        }, ct);
        if (itemsChanged) await ProductService.InvalidateCacheAsync(cache, tenant.OrganizationId, ct);
        return await HsnAsync(id, ct);
    }

    public async Task DeleteHsnCodeAsync(Guid id, CancellationToken ct)
    {
        var h = await db.HsnCodes.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("HSN / SAC code not found.");
        var used = await db.Products.CountAsync(p => p.HsnCode == h.Code, ct);
        if (used > 0) throw new ConflictException($"{used} item(s) use {h.Code}: change them first or make the code inactive.");
        db.HsnCodes.Remove(h);
        await db.SaveChangesAsync(ct);
    }

    internal static void Apply(HsnCode h, UpsertHsnCodeRequest req)
    {
        h.Code = req.Code.Trim();
        h.Kind = Kind(req.Kind, h.Code);
        h.Description = Clean(req.Description);
        h.TaxRate = req.TaxRate;
        h.IsActive = req.IsActive;
    }

    private static string Kind(string? kind, string code)
    {
        if (string.IsNullOrWhiteSpace(kind)) return HsnKind.Of(code);
        var k = kind.Trim().ToUpperInvariant();
        return HsnKind.All.Contains(k) ? k : throw new DomainException("Kind must be HSN (goods) or SAC (services).");
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>
/// What an item may carry: called by <see cref="ProductService"/> inside its transaction when an item is saved.
/// </summary>
public static class ItemMasters
{
    private static readonly Regex HsnPattern = new(HsnCode.Pattern, RegexOptions.Compiled);
    internal static bool IsHsn(string code) => HsnPattern.IsMatch(code);

    /// <summary>
    /// The category name to store: the master's spelling of it; a name not in the master yet is added (active). An inactive
    /// category can stay on an item that already has it, but can't be given to another one.
    /// </summary>
    public static async Task<string?> CategoryAsync(ErpDbContext db, Guid organizationId, string? name, string? current, CancellationToken ct)
    {
        name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        if (name is null) return null;
        var lower = name.ToLowerInvariant();
        var found = await db.ItemCategories.AsNoTracking().FirstOrDefaultAsync(c => c.Name.ToLower() == lower, ct);
        if (found is null)
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO item_categories (organization_id, name, is_active) VALUES ({organizationId}, {name}, true) ON CONFLICT (organization_id, name) DO NOTHING",
                ct);
            return name;
        }
        if (!found.IsActive && found.Name != current)
            throw new DomainException($"Category {found.Name} is inactive; choose another one or make it active in Master › Categories.");
        return found.Name;
    }

    /// <summary>
    /// The HSN / SAC code to store. A changed code must be 4 to 8 digits; a code not in the master yet is added with the item's
    /// GST %. Unchanged codes are kept as they are (older items may have free-text codes).
    /// </summary>
    public static async Task<string?> HsnAsync(ErpDbContext db, Guid organizationId, string? code, string? current, decimal taxRate,
        CancellationToken ct)
    {
        code = string.IsNullOrWhiteSpace(code) ? null : code.Trim();
        if (code is null || code == current) return code;
        if (!IsHsn(code)) throw new DomainException("The HSN / SAC code must be 4 to 8 digits.");
        var found = await db.HsnCodes.AsNoTracking().FirstOrDefaultAsync(h => h.Code == code, ct);
        if (found is null)
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO hsn_codes (organization_id, code, kind, tax_rate, is_active) VALUES ({organizationId}, {code}, {HsnKind.Of(code)}, {taxRate}, true) ON CONFLICT (organization_id, code) DO NOTHING",
                ct);
        }
        else if (!found.IsActive)
            throw new DomainException($"HSN / SAC code {code} is inactive; choose another one or make it active in Master › HSN / SAC Codes.");
        return code;
    }
}
