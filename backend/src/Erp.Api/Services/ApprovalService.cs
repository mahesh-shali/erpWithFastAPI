using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface IApprovalService
{
    Task<IReadOnlyList<ApprovalTypeDto>> TypesAsync(CancellationToken ct);
    Task<IReadOnlyList<PendingApprovalDto>> PendingAsync(string? type, CancellationToken ct);
    Task<ApprovalResultDto> ApproveAsync(string type, Guid id, CancellationToken ct);
    Task<ApprovalResultDto> RejectAsync(string type, Guid id, string reason, CancellationToken ct);
}

/// <summary>
/// Planning › Authorisation: one approval screen for every document type that needs authorising.
/// To add a type (Sales P.O., quotation, leave…): give its entity ApprovalStatus / ApprovedByUserId / ApprovedAt /
/// ApprovalRemarks, add a <see cref="Handler"/> to <see cref="Handlers"/>, and add its table to the lockable tables in
/// SalesSupport.Tx. Rights: the controller checks the "authorisation" page (Read = see, Update = approve / reject).
/// </summary>
public sealed class ApprovalService(ErpDbContext db, ITenantContext tenant, TimeProvider clock) : IApprovalService
{
    public const string PurchaseOrderType = "purchase-order";
    public const string CustomerPoType = "customer-po";
    public const string QuotationType = "quotation";

    private sealed record Handler(
        string Name,
        Func<CancellationToken, Task<List<PendingApprovalDto>>> Pending,
        Func<Guid, CancellationToken, Task<(string Number, Action<string, string?> Set, Func<string> Current)>> Lock);

    private IReadOnlyDictionary<string, Handler> Handlers => new Dictionary<string, Handler>
    {
        [PurchaseOrderType] = new("Purchase Order",
            async ct => await db.PurchaseOrders.AsNoTracking()
                .Where(p => p.ApprovalStatus == ApprovalStatus.Pending && p.Status == PurchaseOrderStatus.Pending)
                .OrderBy(p => p.CreatedAt).Take(500)
                .Select(p => new PendingApprovalDto(PurchaseOrderType, "Purchase Order", p.Id, p.Number, p.PoDate, p.Vendor!.Name,
                    p.GrandTotal, db.Users.Where(u => u.Id == p.CreatedByUserId).Select(u => u.FullName).FirstOrDefault(), p.CreatedAt,
                    "/purchase/orders/" + p.Id))
                .ToListAsync(ct),
            async (id, ct) =>
            {
                var po = await db.LockAsync<PurchaseOrder>("purchase_orders", id, "Purchase order not found.", ct);
                if (po.Status != PurchaseOrderStatus.Pending) throw new DomainException($"This order is {po.Status.ToLowerInvariant()}.");
                return (po.Number, (status, remarks) =>
                {
                    po.ApprovalStatus = status;
                    po.ApprovalRemarks = remarks;
                    po.ApprovedByUserId = tenant.UserId;
                    po.ApprovedAt = clock.GetUtcNow().UtcDateTime;
                }, () => po.ApprovalStatus);
            }),
        [CustomerPoType] = new("Customer P.O.",
            // New drafts, and amendments of confirmed P.O.s (raised by whoever made the amendment).
            async ct => await db.CustomerPos.AsNoTracking()
                .Where(p => p.ApprovalStatus == ApprovalStatus.Pending
                            && (p.Status == CustomerPoStatus.Draft || (p.Status == CustomerPoStatus.Confirmed && p.AmendmentNo > 0)))
                .OrderBy(p => p.CreatedAt).Take(500)
                .Select(p => new { p, amendment = db.CustomerPoAmendments.FirstOrDefault(a => a.CustomerPoId == p.Id && a.AmendmentNo == p.AmendmentNo) })
                .Select(x => new PendingApprovalDto(CustomerPoType,
                    x.p.Status == CustomerPoStatus.Draft ? "Customer P.O." : "Customer P.O. amendment",
                    x.p.Id, x.p.Status == CustomerPoStatus.Draft ? x.p.Number : x.p.Number + " Amd " + x.p.AmendmentNo,
                    x.p.PoDate, x.p.Customer!.Name, x.p.GrandTotal,
                    db.Users.Where(u => u.Id == (x.p.Status == CustomerPoStatus.Draft || x.amendment == null ? x.p.CreatedByUserId : x.amendment.CreatedByUserId))
                        .Select(u => u.FullName).FirstOrDefault(),
                    x.p.Status == CustomerPoStatus.Draft || x.amendment == null ? x.p.CreatedAt : x.amendment.CreatedAt,
                    "/sales/customer-po/" + x.p.Id))
                .ToListAsync(ct),
            async (id, ct) =>
            {
                // The same row lock work orders and invoices take, so nothing is raised against a P.O. mid-decision.
                var po = await db.LockAsync<CustomerPo>("customer_pos", id, "Customer P.O. not found.", ct);
                var amending = po.Status == CustomerPoStatus.Confirmed && po.AmendmentNo > 0;
                if (po.Status != CustomerPoStatus.Draft && !amending) throw new DomainException($"This P.O. is {po.Status.ToLowerInvariant()}.");
                if (!await db.Customers.AnyAsync(c => c.Id == po.CustomerId, ct)) throw new NotFoundException("Customer not found.");
                var amendment = amending
                    ? await db.CustomerPoAmendments.SingleAsync(a => a.CustomerPoId == po.Id && a.AmendmentNo == po.AmendmentNo, ct)
                    : null;
                var lines = amending ? await db.CustomerPoLines.Where(l => l.CustomerPoId == po.Id).ToListAsync(ct) : [];
                return (amending ? $"{po.Number} amendment {po.AmendmentNo}" : po.Number, (status, remarks) =>
                {
                    po.ApprovalStatus = status;
                    po.ApprovalRemarks = remarks;
                    po.ApprovedByUserId = tenant.UserId;
                    po.ApprovedAt = clock.GetUtcNow().UtcDateTime;
                    if (amendment is not null)
                    {
                        amendment.Status = status;
                        amendment.DecidedByUserId = po.ApprovedByUserId;
                        amendment.DecidedAt = po.ApprovedAt;
                        amendment.DecisionRemarks = remarks;
                        // Lowered to what is already invoiced on every line: nothing is left to do.
                        if (status == ApprovalStatus.Authorized && lines.All(l => l.InvoicedQty >= l.Quantity))
                        {
                            po.Status = CustomerPoStatus.Completed;
                            po.CompletedAt = po.ApprovedAt;
                        }
                    }
                    // Authorizing is what confirms a customer P.O.: work orders and invoices can be raised from now on.
                    else if (status == ApprovalStatus.Authorized)
                    {
                        po.Status = CustomerPoStatus.Confirmed;
                        po.ConfirmedAt = po.ApprovedAt;
                    }
                }, () => po.ApprovalStatus);
            }),
        [QuotationType] = new("Quotation",
            async ct => await db.SalesQuotations.AsNoTracking()
                .Where(q => q.ApprovalStatus == ApprovalStatus.Pending && q.Status == QuotationStatus.Open)
                .OrderBy(q => q.CreatedAt).Take(500)
                .Select(q => new PendingApprovalDto(QuotationType, "Quotation", q.Id, q.Number, q.QuoteDate, q.Customer!.Name,
                    q.GrandTotal, db.Users.Where(u => u.Id == q.CreatedByUserId).Select(u => u.FullName).FirstOrDefault(), q.CreatedAt,
                    "/sales/quotations/" + q.Id))
                .ToListAsync(ct),
            async (id, ct) =>
            {
                var q = await db.LockAsync<SalesQuotation>("sales_quotations", id, "Quotation not found.", ct);
                if (q.Status != QuotationStatus.Open) throw new DomainException($"This quotation is {q.Status.ToLowerInvariant()}.");
                return (q.Number, (status, remarks) =>
                {
                    q.ApprovalStatus = status;
                    q.ApprovalRemarks = remarks;
                    q.ApprovedByUserId = tenant.UserId;
                    q.ApprovedAt = clock.GetUtcNow().UtcDateTime;
                }, () => q.ApprovalStatus);
            }),
    };

    private Handler For(string type) =>
        Handlers.TryGetValue(type, out var h) ? h : throw new NotFoundException($"Unknown approval type '{type}'.");

    public async Task<IReadOnlyList<ApprovalTypeDto>> TypesAsync(CancellationToken ct)
    {
        var result = new List<ApprovalTypeDto>();
        foreach (var (type, h) in Handlers) result.Add(new ApprovalTypeDto(type, h.Name, (await h.Pending(ct)).Count));
        return result;
    }

    public async Task<IReadOnlyList<PendingApprovalDto>> PendingAsync(string? type, CancellationToken ct)
    {
        var handlers = string.IsNullOrWhiteSpace(type) ? Handlers.Values : [For(type)];
        var all = new List<PendingApprovalDto>();
        foreach (var h in handlers) all.AddRange(await h.Pending(ct));
        return all.OrderBy(a => a.CreatedAt).ToList();
    }

    public Task<ApprovalResultDto> ApproveAsync(string type, Guid id, CancellationToken ct) => DecideAsync(type, id, ApprovalStatus.Authorized, null, ct);

    public Task<ApprovalResultDto> RejectAsync(string type, Guid id, string reason, CancellationToken ct) =>
        DecideAsync(type, id, ApprovalStatus.Rejected, reason.Trim(), ct);

    private async Task<ApprovalResultDto> DecideAsync(string type, Guid id, string decision, string? remarks, CancellationToken ct)
    {
        var h = For(type);
        return await db.InTransactionAsync(async () =>
        {
            var (number, set, current) = await h.Lock(id, ct);
            if (current() != ApprovalStatus.Pending)
                throw new ConflictException($"{number} is already {current().ToLowerInvariant()}.");
            set(decision, remarks);
            await db.SaveChangesAsync(ct);
            return new ApprovalResultDto(type, id, number, decision);
        }, ct);
    }
}
