using Erp.Api.Services;
using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;

namespace Erp.Api.Controllers;

/// <summary>Master › Vendors: suppliers with contact, tax and bank details. Same shape as Customers.</summary>
[ApiController]
[Route("api/vendors")]
public class VendorsController(ErpDbContext db) : ControllerBase
{
    private static readonly Expression<Func<Vendor, VendorDto>> Projection = v => new VendorDto(v.Id, v.Name, v.ContactPerson,
        v.Email, v.Phone, v.TaxId, v.Pan, v.Address, v.City, v.State, v.PostalCode, v.Country, v.PaymentTermsDays,
        v.BankName, v.BankAccountNo, v.BankIfsc, v.Notes);
    private static readonly Func<Vendor, VendorDto> Map = Projection.Compile();

    /// <summary>Search matches name, contact person, city or GSTIN.</summary>
    [HttpGet, RequirePage(PageKeys.Vendors)]
    public async Task<PagedResult<VendorDto>> List([FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.Vendors.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = $"%{search.Trim()}%";
            q = q.Where(v => EF.Functions.ILike(v.Name, like) || EF.Functions.ILike(v.ContactPerson!, like)
                || EF.Functions.ILike(v.City!, like) || EF.Functions.ILike(v.TaxId!, like));
        }
        var total = await q.LongCountAsync(ct);
        var items = await q.OrderBy(v => v.Name).ThenBy(v => v.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).Select(Projection).ToListAsync(ct);
        return new PagedResult<VendorDto>(items, page, pageSize, total);
    }

    [HttpGet("{id:guid}"), RequirePage(PageKeys.Vendors)]
    public async Task<ActionResult<VendorDto>> Get(Guid id, CancellationToken ct)
    {
        var v = await db.Vendors.AsNoTracking().Where(x => x.Id == id).Select(Projection).FirstOrDefaultAsync(ct);
        if (v is null) return NotFound();
        return v;
    }

    [HttpPost, RequirePage(PageKeys.Vendors, PageAction.Write)]
    public async Task<ActionResult<VendorDto>> Create(UpsertVendorRequest req, CancellationToken ct)
    {
        var v = new Vendor { Id = Guid.NewGuid() };
        Apply(v, req);
        db.Vendors.Add(v);
        await db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(Get), new { id = v.Id }, Map(v));
    }

    [HttpPut("{id:guid}"), RequirePage(PageKeys.Vendors, PageAction.Update)]
    public async Task<ActionResult<VendorDto>> Update(Guid id, UpsertVendorRequest req, CancellationToken ct)
    {
        var v = await db.Vendors.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return NotFound();
        Apply(v, req);
        await db.SaveChangesAsync(ct);
        return Map(v);
    }

    /// <summary>A vendor with purchase orders can't be deleted (the orders must keep their vendor). Add GRNs and bills here too.</summary>
    [HttpDelete("{id:guid}"), RequirePage(PageKeys.Vendors, PageAction.Delete)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        if (await db.PurchaseOrders.AnyAsync(p => p.VendorId == id, ct) || await db.ExpenseBills.AnyAsync(b => b.VendorId == id, ct)
            || await db.BankTransactions.AnyAsync(t => t.VendorId == id, ct) || await db.JournalLines.AnyAsync(l => l.VendorId == id, ct))
            throw new ConflictException("This vendor has purchase orders, expense bills, payments or journal vouchers and can't be deleted.");
        var deleted = await db.Vendors.Where(v => v.Id == id).ExecuteDeleteAsync(ct);
        if (deleted == 0) return NotFound();
        return NoContent();
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    internal static void Apply(Vendor v, UpsertVendorRequest req)
    {
        v.Name = req.Name.Trim();
        v.ContactPerson = Clean(req.ContactPerson);
        v.Email = Clean(req.Email);
        v.Phone = Clean(req.Phone);
        v.TaxId = Clean(req.TaxId)?.ToUpperInvariant();
        v.Pan = Clean(req.Pan)?.ToUpperInvariant();
        v.Address = Clean(req.Address);
        v.City = Clean(req.City);
        v.State = IndianStates.Normalize(req.State, req.Country);
        v.PostalCode = Clean(req.PostalCode);
        v.Country = Clean(req.Country);
        v.PaymentTermsDays = req.PaymentTermsDays;
        v.BankName = Clean(req.BankName);
        v.BankAccountNo = Clean(req.BankAccountNo)?.ToUpperInvariant();
        v.BankIfsc = Clean(req.BankIfsc)?.ToUpperInvariant();
        v.Notes = Clean(req.Notes);
    }
}
