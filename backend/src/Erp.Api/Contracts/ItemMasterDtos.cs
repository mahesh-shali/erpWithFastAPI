using System.ComponentModel.DataAnnotations;

namespace Erp.Api.Contracts;

// ---------- Categories and HSN / SAC codes (Master › Inventory) ----------
public record UpsertItemCategoryRequest([Required, MaxLength(100)] string Name, [MaxLength(300)] string? Description, bool IsActive = true);
/// <param name="ItemCount">Items with this category.</param>
public record ItemCategoryDto(Guid Id, string Name, string? Description, bool IsActive, int ItemCount);

/// <param name="Kind">HSN or SAC; null = from the code (99… = SAC).</param>
/// <param name="ApplyToItems">On update: also set the GST % of every item with this code to <paramref name="TaxRate"/>.</param>
public record UpsertHsnCodeRequest(
    [Required, RegularExpression("^[0-9]{4,8}$", ErrorMessage = "The code must be 4 to 8 digits.")] string Code,
    [MaxLength(3)] string? Kind,
    [MaxLength(300)] string? Description,
    [Range(0, 100)] decimal TaxRate,
    bool IsActive = true,
    bool ApplyToItems = false);
public record HsnCodeDto(Guid Id, string Code, string Kind, string? Description, decimal TaxRate, bool IsActive, int ItemCount);
