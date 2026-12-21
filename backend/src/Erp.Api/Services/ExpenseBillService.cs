using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface IExpenseBillService
{
    Task<PagedResult<ExpenseBillSummaryDto>> ListAsync(string? status, Guid? vendorId, string? search, int page, int pageSize, CancellationToken ct);
    Task<ExpenseBillDto> GetAsync(Guid id, CancellationToken ct);
    Task<ExpenseBillDto> CreateAsync(CreateExpenseBillRequest req, CancellationToken ct);
    Task<ExpenseBillDto> CancelAsync(Guid id, CancellationToken ct);
}

/// <summary>Bills for services and expenses (EXP/001/2026-27): no goods, no stock. Saved = booked; a mistake is cancelled and booked again.</summary>
public sealed class ExpenseBillService(ErpDbContext db, IStockPosting posting, ITenantContext tenant, TimeProvider clock) : IExpenseBillService
{
    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public async Task<PagedResult<ExpenseBillSummaryDto>> ListAsync(string? status, Guid? vendorId, string? search, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.ExpenseBills.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(b => b.Status == status);
        if (vendorId is { } vid) q = q.Where(b => b.VendorId == vid);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = $"%{search.Trim()}%";
            q = q.Where(b => EF.Functions.ILike(b.Number, s) || EF.Functions.ILike(b.VendorBillNo, s) || EF.Functions.ILike(b.Head, s)
                             || EF.Functions.ILike(b.Vendor!.Name, s));
        }
        var total = await q.LongCountAsync(ct);
        var items = await q.OrderByDescending(b => b.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(b => new { b.Id, b.Number, b.BillDate, Vendor = b.Vendor!.Name, b.Head, b.VendorBillNo, b.DueDate, b.GrandTotal, b.Status }).ToListAsync(ct);
        var ids = items.Select(b => b.Id).ToList();
        var open = await db.Rows(SettlementKind.ExpenseBill).Where(r => ids.Contains(r.DocumentId)).ToDictionaryAsync(r => r.DocumentId, ct);
        return new PagedResult<ExpenseBillSummaryDto>(items.Select(b => new ExpenseBillSummaryDto(b.Id, b.Number, b.BillDate, b.Vendor, b.Head, b.VendorBillNo,
            b.DueDate, b.GrandTotal, b.Status == DocStatus.Submitted ? open[b.Id].Outstanding : 0, b.Status)).ToList(), page, pageSize, total);
    }

    public async Task<ExpenseBillDto> GetAsync(Guid id, CancellationToken ct)
    {
        var b = await db.ExpenseBills.AsNoTracking().Include(x => x.Vendor).Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new NotFoundException("Expense bill not found.");
        var companyState = await db.Organizations.AsNoTracking().Where(o => o.Id == tenant.OrganizationId).Select(o => o.State).FirstOrDefaultAsync(ct);
        var createdBy = await db.Users.AsNoTracking().Where(u => u.Id == b.CreatedByUserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        return new ExpenseBillDto(b.Id, b.Number, b.VendorId, b.Vendor!.Name, b.Vendor.TaxId, b.Head, b.BillDate, b.VendorBillNo, b.VendorBillDate, b.DueDate,
            b.Remarks, b.Status, b.SubTotal, b.TaxTotal, b.RoundOff, b.GrandTotal, SalesInvoiceService.IsInterState(companyState, b.VendorState, b.VendorCountry),
            AmountInWords.Rupees(b.GrandTotal), createdBy, b.CreatedAt, b.CancelledAt,
            b.Lines.OrderBy(l => l.LineNo).Select(l => new ExpenseBillLineDto(l.LineNo, l.Description, l.SacCode, l.Amount, l.TaxRate, l.TaxAmount)).ToList());
    }

    public async Task<ExpenseBillDto> CreateAsync(CreateExpenseBillRequest req, CancellationToken ct)
    {
        var today = clock.BusinessDate();
        var date = req.BillDate ?? today;
        if (date > today || req.VendorBillDate > today) throw new DomainException("The date can't be in the future.");
        if (req.DueDate < req.VendorBillDate) throw new DomainException("The due date can't be before the vendor's bill date.");
        var vendor = await db.Vendors.AsNoTracking().FirstOrDefaultAsync(v => v.Id == req.VendorId, ct) ?? throw new NotFoundException("Vendor not found.");
        var billNo = req.VendorBillNo.Trim();

        var lines = req.Lines.Select((l, i) =>
        {
            var (_, _, amount, tax) = Money.Line(1, l.Amount, 0, l.TaxRate);
            return new ExpenseBillLine
            {
                LineNo = i + 1, Description = l.Description.Trim(), SacCode = Clean(l.SacCode), Amount = amount, TaxRate = Money.R2(l.TaxRate), TaxAmount = tax,
            };
        }).ToList();
        var (sub, taxTotal) = (lines.Sum(l => l.Amount), lines.Sum(l => l.TaxAmount));
        var (grand, roundOff) = Money.RoundToRupee(sub + taxTotal);

        var id = await db.InTransactionAsync(async () =>
        {
            var number = await posting.NextFyNumberAsync("EXP", date, ct); // also makes two saves of the same bill wait for each other
            var booked = await db.ExpenseBills.Where(b => b.VendorId == vendor.Id && b.Status != DocStatus.Cancelled && b.VendorBillNo.ToLower() == billNo.ToLower())
                .Select(b => b.Number).FirstOrDefaultAsync(ct);
            if (booked is not null) throw new DomainException($"{vendor.Name}'s bill {billNo} is already booked as {booked}.");
            var b = new ExpenseBill
            {
                Id = Guid.NewGuid(), Number = number, VendorId = vendor.Id, VendorState = vendor.State, VendorCountry = vendor.Country, Head = req.Head.Trim(), BillDate = date, VendorBillNo = billNo,
                VendorBillDate = req.VendorBillDate, DueDate = req.DueDate ?? req.VendorBillDate.AddDays(vendor.PaymentTermsDays), Remarks = Clean(req.Remarks),
                SubTotal = sub, TaxTotal = taxTotal, RoundOff = roundOff, GrandTotal = grand, CreatedByUserId = tenant.UserId,
                // New instances per attempt: a retried transaction clears the change tracker.
                Lines = lines.Select(l => new ExpenseBillLine
                {
                    LineNo = l.LineNo, Description = l.Description, SacCode = l.SacCode, Amount = l.Amount, TaxRate = l.TaxRate, TaxAmount = l.TaxAmount,
                }).ToList(),
            };
            db.ExpenseBills.Add(b);
            await db.SaveChangesAsync(ct);
            return b.Id;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<ExpenseBillDto> CancelAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var b = await db.LockAsync<ExpenseBill>("expense_bills", id, "Expense bill not found.", ct);
            if (b.Status != DocStatus.Submitted) throw new DomainException("This expense bill is already cancelled.");
            await db.EnsureNotSettledAsync(SettlementKind.ExpenseBill, id, ct);
            b.Status = DocStatus.Cancelled;
            b.CancelledAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }
}
