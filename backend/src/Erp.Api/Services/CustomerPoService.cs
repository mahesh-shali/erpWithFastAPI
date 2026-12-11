using System.Text.Json;
using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface ICustomerPoService
{
    Task<PagedResult<CustomerPoSummaryDto>> ListAsync(string? status, string? approval, Guid? customerId, string? search, int page, int pageSize,
        CancellationToken ct);
    Task<CustomerPoDto> GetAsync(Guid id, CancellationToken ct);
    Task<CustomerPoDto> CreateAsync(UpsertCustomerPoRequest req, CancellationToken ct);
    Task<CustomerPoDto> UpdateAsync(Guid id, UpsertCustomerPoRequest req, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
    Task<CustomerPoDto> CancelAsync(Guid id, CancellationToken ct);
    Task<CustomerPoDto> RecordContractReviewAsync(Guid id, ChecklistResultRequest req, CancellationToken ct);
    Task<CustomerPoDto> RecordRiskAnalysisAsync(Guid id, ChecklistResultRequest req, CancellationToken ct);
}

/// <summary>
/// Customer P.O.: Draft (editable; approval Pending, or Rejected until saved again) → Confirmed when authorized in
/// Planning › Authorisation (<see cref="ApprovalService"/>; work orders and invoices may then be raised) → Completed when
/// every line is fully invoiced; Cancelled only while nothing has been produced or invoiced against it.
/// Produced/invoiced quantities are kept by the work order and invoice services under a row lock on the P.O.
/// A confirmed P.O. gets a contract review (checklist + Accepted / Accepted with Deviations / Not Accepted), then a risk
/// analysis (checklist + Low / Medium / High); both are records, they don't block production or dispatch.
/// A confirmed P.O. can be amended (<see cref="UpdateAsync"/>): see <see cref="AmendAsync"/>.
/// </summary>
public sealed class CustomerPoService(ErpDbContext db, IStockPosting posting, ITenantContext tenant, TimeProvider clock) : ICustomerPoService
{
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<PagedResult<CustomerPoSummaryDto>> ListAsync(string? status, string? approval, Guid? customerId, string? search,
        int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.CustomerPos.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.Status == status);
        if (!string.IsNullOrWhiteSpace(approval)) q = q.Where(p => p.ApprovalStatus == approval);
        if (customerId is not null) q = q.Where(p => p.CustomerId == customerId);
        if (!string.IsNullOrWhiteSpace(search))
            q = q.Where(p => EF.Functions.ILike(p.Number, $"%{search}%") || EF.Functions.ILike(p.CustomerPoNo, $"%{search}%")
                             || EF.Functions.ILike(p.Customer!.Name, $"%{search}%"));
        var total = await q.LongCountAsync(ct);
        var items = await q.OrderByDescending(p => p.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new CustomerPoSummaryDto(p.Id, p.Number, p.Customer!.Name, p.CustomerPoNo, p.PoDate, p.DeliveryDate, p.Status,
                p.ApprovalStatus, p.Lines.Count, p.GrandTotal, p.Lines.Sum(l => l.Quantity), p.Lines.Sum(l => l.ProducedQty), p.Lines.Sum(l => l.InvoicedQty),
                p.CreatedAt, p.ContractReview, p.RiskLevel, p.AmendmentNo))
            .ToListAsync(ct);
        return new PagedResult<CustomerPoSummaryDto>(items, page, pageSize, total);
    }

    public async Task<CustomerPoDto> GetAsync(Guid id, CancellationToken ct)
    {
        var po = await db.CustomerPos.AsNoTracking().Include(p => p.Customer).Include(p => p.Quotation)
            .Include(p => p.Lines.OrderBy(l => l.LineNo)).ThenInclude(l => l.Product!).ThenInclude(p => p.Uom)
            .AsSplitQuery().FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Customer P.O. not found.");
        var wos = await db.WorkOrders.AsNoTracking().Where(w => w.CustomerPoId == id).OrderBy(w => w.CreatedAt)
            .Select(w => new DocumentLinkDto(w.Id, w.Number, w.Status, w.PostingDate, w.TotalCost, w.Product!.Sku + " × " + w.Quantity))
            .ToListAsync(ct);
        var invoices = await db.SalesInvoices.AsNoTracking().Where(i => i.CustomerPoId == id).OrderBy(i => i.CreatedAt)
            .Select(i => new DocumentLinkDto(i.Id, i.Number, i.Status, i.InvoiceDate, i.GrandTotal, null)).ToListAsync(ct);
        var challans = await db.DeliveryChallans.AsNoTracking().Where(d => d.CustomerPoId == id).OrderBy(d => d.CreatedAt)
            .Select(d => new DocumentLinkDto(d.Id, d.Number, d.Status, d.ChallanDate, d.TotalValue, d.Lines.Sum(l => l.Quantity) + " pcs"))
            .ToListAsync(ct);
        var proformas = await db.ProformaInvoices.AsNoTracking().Where(x => x.CustomerPoId == id).OrderBy(x => x.CreatedAt)
            .Select(x => new DocumentLinkDto(x.Id, x.Number, x.Status, x.ProformaDate, x.GrandTotal, null)).ToListAsync(ct);
        var amendments = await db.CustomerPoAmendments.AsNoTracking().Where(a => a.CustomerPoId == id).OrderBy(a => a.AmendmentNo).ToListAsync(ct);
        var used = await LinesWithDocumentsAsync(po.Lines.Select(l => l.Id).ToList(), ct);
        var userIds = new[] { po.ApprovedByUserId, po.ContractReviewByUserId, po.RiskByUserId }
            .Concat(amendments.SelectMany(a => new Guid?[] { a.CreatedByUserId, a.DecidedByUserId }))
            .OfType<Guid>().Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        string? Name(Guid? uid) => uid is { } u && names.TryGetValue(u, out var n) ? n : null;
        var answers = await db.ChecklistAnswers.AsNoTracking()
            .Where(a => a.DocumentId == id && (a.Kind == ChecklistKind.ContractReview || a.Kind == ChecklistKind.RiskAnalysis))
            .OrderBy(a => a.LineNo).ToListAsync(ct);
        List<ChecklistAnswerDto> Of(string kind) =>
            answers.Where(a => a.Kind == kind).Select(a => new ChecklistAnswerDto(a.LineNo, a.QuestionId, a.Question, a.Answer, a.Remarks)).ToList();
        var review = po.ContractReview is { } r
            ? new ChecklistResultDto(r, po.ContractReviewRemarks, Name(po.ContractReviewByUserId), po.ContractReviewAt, Of(ChecklistKind.ContractReview))
            : null;
        var risk = po.RiskLevel is { } level
            ? new ChecklistResultDto(level, po.RiskRemarks, Name(po.RiskByUserId), po.RiskAt, Of(ChecklistKind.RiskAnalysis))
            : null;
        var current = Version(po, po.Lines.Select(l => l.Product!).DistinctBy(p => p.Id).ToDictionary(p => p.Id));
        var history = amendments.Select((a, i) => new CustomerPoAmendmentDto(a.Id, a.AmendmentNo, a.Reason, a.Status, Name(a.CreatedByUserId),
            a.CreatedAt, Name(a.DecidedByUserId), a.DecidedAt, a.DecisionRemarks, Parse(a.Previous),
            i + 1 < amendments.Count ? Parse(amendments[i + 1].Previous) : current)).ToList();
        return ToDto(po, Name(po.ApprovedByUserId), wos, invoices, challans, used) with
        {
            ContractReview = review, RiskAnalysis = risk, ProformaInvoices = proformas, AmendmentNo = po.AmendmentNo, Amendments = history,
        };
    }

    /// <summary>Contract review of a confirmed P.O.; a review that doesn't accept it clears the risk analysis.</summary>
    public async Task<CustomerPoDto> RecordContractReviewAsync(Guid id, ChecklistResultRequest req, CancellationToken ct)
    {
        if (!ContractReviewResult.All.Contains(req.Result))
            throw new DomainException("The result must be Accepted, Accepted with Deviations or Not Accepted.");
        if (req.Result == ContractReviewResult.NotAccepted && string.IsNullOrWhiteSpace(req.Remarks))
            throw new DomainException("Say why the order is not accepted.");
        if (req.Result == ContractReviewResult.WithDeviations && string.IsNullOrWhiteSpace(req.Remarks))
            throw new DomainException("Record the deviations agreed with the customer.");
        var answers = Checklists.Validate(req.Answers);
        await db.InTransactionAsync(async () =>
        {
            var po = await db.LockAsync<CustomerPo>("customer_pos", id, "Customer P.O. not found.", ct);
            EnsureConfirmed(po, "contract review");
            await Checklists.ReplaceAsync(db, ChecklistKind.ContractReview, id, answers, ct);
            po.ContractReview = req.Result;
            po.ContractReviewRemarks = Clean(req.Remarks);
            po.ContractReviewByUserId = tenant.UserId;
            po.ContractReviewAt = clock.GetUtcNow().UtcDateTime;
            if (!ContractReviewResult.Accepts(req.Result) && po.RiskLevel is not null)
            {
                await db.ChecklistAnswers.Where(a => a.Kind == ChecklistKind.RiskAnalysis && a.DocumentId == id).ExecuteDeleteAsync(ct);
                po.RiskLevel = null;
                po.RiskRemarks = null;
                po.RiskByUserId = null;
                po.RiskAt = null;
            }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    /// <summary>Risk analysis of a confirmed P.O. whose contract review accepted it; a High risk needs remarks (how it is handled).</summary>
    public async Task<CustomerPoDto> RecordRiskAnalysisAsync(Guid id, ChecklistResultRequest req, CancellationToken ct)
    {
        if (!RiskLevel.All.Contains(req.Result)) throw new DomainException("The risk must be Low, Medium or High.");
        if (req.Result == RiskLevel.High && string.IsNullOrWhiteSpace(req.Remarks))
            throw new DomainException("Say how the high risk will be handled.");
        var answers = Checklists.Validate(req.Answers);
        await db.InTransactionAsync(async () =>
        {
            var po = await db.LockAsync<CustomerPo>("customer_pos", id, "Customer P.O. not found.", ct);
            EnsureConfirmed(po, "risk analysis");
            if (po.ContractReview is null) throw new DomainException("Record the contract review first.");
            if (!ContractReviewResult.Accepts(po.ContractReview)) throw new DomainException("The contract review did not accept this P.O.");
            await Checklists.ReplaceAsync(db, ChecklistKind.RiskAnalysis, id, answers, ct);
            po.RiskLevel = req.Result;
            po.RiskRemarks = Clean(req.Remarks);
            po.RiskByUserId = tenant.UserId;
            po.RiskAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    private static void EnsureConfirmed(CustomerPo po, string what)
    {
        if (po.Status != CustomerPoStatus.Confirmed)
            throw new DomainException(po.Status == CustomerPoStatus.Draft
                ? $"Authorize the P.O. before its {what}."
                : $"A {po.Status.ToLowerInvariant()} P.O. can't get a {what}.");
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public async Task<CustomerPoDto> CreateAsync(UpsertCustomerPoRequest req, CancellationToken ct)
    {
        var products = await ValidateAsync(null, req, ct);
        var id = await db.InTransactionAsync(async () =>
        {
            var po = new CustomerPo
            {
                Id = Guid.NewGuid(), Number = await posting.NextNumberAsync("CPO", ct),
                CreatedByUserId = tenant.UserId, Status = CustomerPoStatus.Draft,
            };
            Apply(po, req, products);
            if (req.QuotationId is { } quotationId) await WinQuotationAsync(po, quotationId, ct);
            db.CustomerPos.Add(po);
            await db.SaveChangesAsync(ct);
            return po.Id;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<CustomerPoDto> UpdateAsync(Guid id, UpsertCustomerPoRequest req, CancellationToken ct)
    {
        var products = await ValidateAsync(id, req, ct);
        await db.InTransactionAsync(async () =>
        {
            // Under the P.O. lock, like authorizing it and every document raised from it.
            var po = await db.LockAsync<CustomerPo>("customer_pos", id, "Customer P.O. not found.", ct);
            if (po.Status == CustomerPoStatus.Confirmed)
            {
                await AmendAsync(po, req, products, ct);
                await db.SaveChangesAsync(ct);
                return true;
            }
            if (po.Status != CustomerPoStatus.Draft) throw new DomainException($"A {po.Status.ToLowerInvariant()} P.O. can't be edited.");
            await db.Entry(po).Collection(p => p.Lines).LoadAsync(ct);
            db.CustomerPoLines.RemoveRange(po.Lines);
            po.Lines = [];
            Apply(po, req, products);
            // A rejected P.O. goes back for approval once it has been changed.
            if (po.ApprovalStatus == ApprovalStatus.Rejected) po.ApprovalStatus = ApprovalStatus.Pending;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct) =>
        await db.InTransactionAsync(async () =>
        {
            var quotationId = await db.CustomerPos.Where(p => p.Id == id).Select(p => p.QuotationId).FirstOrDefaultAsync(ct);
            // Lock order quotation, then P.O. (as on create).
            var quotation = quotationId is { } qid
                ? await db.LockAsync<SalesQuotation>("sales_quotations", qid, "Quotation not found.", ct) : null;
            var po = await db.LockAsync<CustomerPo>("customer_pos", id, "Customer P.O. not found.", ct);
            if (po.Status != CustomerPoStatus.Draft) throw new DomainException("Only drafts can be deleted; cancel a confirmed P.O. instead.");
            db.CustomerPos.Remove(po);
            // The quotation is open again when nothing else was made from it.
            if (quotation is { Status: QuotationStatus.Won }
                && !await db.CustomerPos.AnyAsync(p => p.QuotationId == quotation.Id && p.Id != id && p.Status != CustomerPoStatus.Cancelled, ct))
            {
                quotation.Status = QuotationStatus.Open;
                quotation.ClosedAt = null;
            }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    /// <summary>The quotation the new P.O. is made from: authorized, open, same customer; it becomes Won (under its lock).</summary>
    private async Task WinQuotationAsync(CustomerPo po, Guid quotationId, CancellationToken ct)
    {
        var q = await db.LockAsync<SalesQuotation>("sales_quotations", quotationId, "Quotation not found.", ct);
        if (q.CustomerId != po.CustomerId) throw new DomainException($"Quotation {q.Number} is for another customer.");
        if (q.Status != QuotationStatus.Open) throw new DomainException($"Quotation {q.Number} is already {q.Status.ToLowerInvariant()}.");
        if (q.ApprovalStatus != ApprovalStatus.Authorized) throw new DomainException($"Quotation {q.Number} isn't authorized yet.");
        q.Status = QuotationStatus.Won;
        q.ClosedAt = clock.GetUtcNow().UtcDateTime;
        po.QuotationId = q.Id;
    }

    public async Task<CustomerPoDto> CancelAsync(Guid id, CancellationToken ct)
    {
        await db.InTransactionAsync(async () =>
        {
            var po = await db.LockAsync<CustomerPo>("customer_pos", id, "Customer P.O. not found.", ct);
            if (po.Status != CustomerPoStatus.Confirmed) throw new DomainException("Only confirmed P.O.s can be cancelled.");
            // Work orders and invoices lock the P.O. too, so none can be raised between this check and the update.
            if (await db.WorkOrders.AnyAsync(w => w.CustomerPoId == id && w.Status != DocStatus.Cancelled, ct)
                || await db.SalesInvoices.AnyAsync(i => i.CustomerPoId == id && i.Status != DocStatus.Cancelled, ct)
                || await db.DeliveryChallans.AnyAsync(d => d.CustomerPoId == id && d.Status != DocStatus.Cancelled, ct))
                throw new DomainException("This P.O. has work orders, delivery challans or invoices. Delete or cancel them first.");
            if (await db.ProformaInvoices.AnyAsync(x => x.CustomerPoId == id && x.Status != DocStatus.Cancelled, ct))
                throw new DomainException("This P.O. has proforma invoices. Delete or cancel them first.");
            po.Status = CustomerPoStatus.Cancelled;
            po.CancelledAt = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return await GetAsync(id, ct);
    }

    private void Apply(CustomerPo po, UpsertCustomerPoRequest req, IReadOnlyDictionary<Guid, Product> products)
    {
        po.CustomerId = req.CustomerId;
        po.CustomerPoNo = req.CustomerPoNo.Trim();
        po.PoDate = req.PoDate ?? Today;
        po.DeliveryDate = req.DeliveryDate;
        po.Remarks = string.IsNullOrWhiteSpace(req.Remarks) ? null : req.Remarks.Trim();
        po.Lines = req.Lines.Select((l, i) =>
        {
            var line = new CustomerPoLine { LineNo = i + 1 };
            Price(line, l, products);
            return line;
        }).ToList();
        Total(po);
    }

    /// <summary>Item, quantity, rate and GST of a line, and its amounts.</summary>
    private static void Price(CustomerPoLine line, CustomerPoLineRequest l, IReadOnlyDictionary<Guid, Product> products)
    {
        // Rate and GST % are stored with 2 decimals, so the amount is worked out from the stored values (3 × 33.333 → 99.99, not 100).
        var taxRate = Money.R2(l.TaxRate ?? products[l.ProductId].TaxRate);
        var rate = Money.R2(l.Rate);
        var (_, _, amount, tax) = Money.Line(l.Quantity, rate, 0, taxRate);
        line.ProductId = l.ProductId;
        line.Quantity = l.Quantity;
        line.Rate = rate;
        line.TaxRate = taxRate;
        line.Amount = amount;
        line.TaxAmount = tax;
    }

    private static void Total(CustomerPo po)
    {
        po.SubTotal = po.Lines.Sum(l => l.Amount);
        po.TaxTotal = po.Lines.Sum(l => l.TaxAmount);
        po.GrandTotal = po.SubTotal + po.TaxTotal;
    }

    /// <summary>
    /// Changes a confirmed P.O. (called under its lock). The first change after an authorization starts amendment n + 1, keeping
    /// the version it replaces; further changes before the decision (e.g. after a rejection) update that same amendment. The P.O.
    /// stays Confirmed with approval Pending, and documents can't be raised or submitted from it until it is authorized
    /// (<see cref="CustomerPoRules.EnsureReleased"/>). Lines with documents against them keep their item and can't be removed,
    /// and their quantity can't go below what is produced, dispatched or invoiced; a new rate applies to future invoices only.
    /// </summary>
    private async Task AmendAsync(CustomerPo po, UpsertCustomerPoRequest req, IReadOnlyDictionary<Guid, Product> products, CancellationToken ct)
    {
        if (req.CustomerId != po.CustomerId) throw new DomainException("The customer of a confirmed P.O. can't be changed.");
        var reason = Clean(req.AmendmentReason) ?? throw new DomainException("Give the reason for the amendment.");
        await db.Entry(po).Collection(p => p.Lines).LoadAsync(ct);
        var existing = po.Lines.ToDictionary(l => l.Id);
        var names = await db.Products.AsNoTracking().Where(p => existing.Values.Select(l => l.ProductId).Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        foreach (var (pid, p) in products) names.TryAdd(pid, p);
        var before = Version(po, names);
        var used = await LinesWithDocumentsAsync(existing.Keys.ToList(), ct);
        string Label(CustomerPoLine l) => $"Line {l.LineNo} ({names[l.ProductId].Sku})";

        var kept = req.Lines.Where(l => l.LineId is not null).Select(l => l.LineId!.Value).ToList();
        if (kept.Distinct().Count() != kept.Count) throw new DomainException("A P.O. line appears twice.");
        if (kept.Any(k => !existing.ContainsKey(k))) throw new NotFoundException("P.O. line not found.");
        // New lines are numbered after every line the P.O. had, so a removed line's number isn't given to another item.
        var next = existing.Values.Select(l => l.LineNo).DefaultIfEmpty(0).Max();
        foreach (var gone in existing.Values.Where(l => !kept.Contains(l.Id)).ToList())
        {
            if (used.Contains(gone.Id) || Done(gone) > 0)
                throw new DomainException($"{Label(gone)} has documents against it and can't be removed.");
            po.Lines.Remove(gone);
            db.CustomerPoLines.Remove(gone);
        }
        foreach (var l in req.Lines)
        {
            if (l.LineId is { } lineId)
            {
                var line = existing[lineId];
                if (line.ProductId != l.ProductId && (used.Contains(lineId) || Done(line) > 0))
                    throw new DomainException($"{Label(line)} has documents against it; its item can't be changed.");
                if (l.Quantity < Done(line))
                    throw new DomainException($"{Label(line)}: {Done(line)} already produced, dispatched or invoiced; the quantity can't be lower.");
                Price(line, l, products);
            }
            else
            {
                var line = new CustomerPoLine { LineNo = ++next };
                Price(line, l, products);
                po.Lines.Add(line);
            }
        }
        po.CustomerPoNo = req.CustomerPoNo.Trim();
        po.PoDate = req.PoDate ?? po.PoDate;
        po.DeliveryDate = req.DeliveryDate;
        po.Remarks = Clean(req.Remarks);
        Total(po);

        var inProgress = po.ApprovalStatus != ApprovalStatus.Authorized;
        if (inProgress)
        {
            var amendment = await db.CustomerPoAmendments.SingleAsync(a => a.CustomerPoId == po.Id && a.AmendmentNo == po.AmendmentNo, ct);
            amendment.Reason = reason;
            amendment.Status = ApprovalStatus.Pending;
        }
        else
        {
            var after = Version(po, names);
            if (Same(before, after)) throw new DomainException("Nothing was changed.");
            po.AmendmentNo++;
            db.CustomerPoAmendments.Add(new CustomerPoAmendment
            {
                CustomerPoId = po.Id, AmendmentNo = po.AmendmentNo, Reason = reason, Status = ApprovalStatus.Pending,
                Previous = JsonSerializer.Serialize(before), CreatedByUserId = tenant.UserId, CreatedAt = clock.GetUtcNow().UtcDateTime,
            });
        }
        po.ApprovalStatus = ApprovalStatus.Pending;
    }

    /// <summary>What is already done on a line: produced, dispatched or invoiced, whichever is most.</summary>
    private static int Done(CustomerPoLine l) => Math.Max(l.ProducedQty, Math.Max(l.DispatchedQty, l.InvoicedQty));

    /// <summary>P.O. lines that a work order, delivery challan, invoice or proforma invoice (any status) points at.</summary>
    private async Task<HashSet<Guid>> LinesWithDocumentsAsync(List<Guid> lineIds, CancellationToken ct)
    {
        var used = new HashSet<Guid>();
        used.UnionWith(await db.WorkOrders.Where(w => w.CustomerPoLineId != null && lineIds.Contains(w.CustomerPoLineId.Value))
            .Select(w => w.CustomerPoLineId!.Value).Distinct().ToListAsync(ct));
        used.UnionWith(await db.SalesInvoiceLines.Where(l => l.CustomerPoLineId != null && lineIds.Contains(l.CustomerPoLineId.Value))
            .Select(l => l.CustomerPoLineId!.Value).Distinct().ToListAsync(ct));
        used.UnionWith(await db.DeliveryChallanLines.Where(l => lineIds.Contains(l.CustomerPoLineId)).Select(l => l.CustomerPoLineId).Distinct().ToListAsync(ct));
        used.UnionWith(await db.ProformaInvoiceLines.Where(l => lineIds.Contains(l.CustomerPoLineId)).Select(l => l.CustomerPoLineId).Distinct().ToListAsync(ct));
        return used;
    }

    /// <summary>The P.O. as it stands, with item SKU and name from <paramref name="items"/> (by product id).</summary>
    private static CustomerPoVersionDto Version(CustomerPo po, IReadOnlyDictionary<Guid, Product> items) =>
        new(po.CustomerPoNo, po.PoDate, po.DeliveryDate, po.Remarks, po.SubTotal, po.TaxTotal, po.GrandTotal,
            po.Lines.OrderBy(l => l.LineNo).Select(l => new CustomerPoVersionLineDto(l.LineNo, l.ProductId, items[l.ProductId].Sku,
                items[l.ProductId].Name, l.Quantity, l.Rate, l.TaxRate, l.Amount, l.TaxAmount)).ToList());

    /// <summary>Same header and lines (decimals compared by value: 500.00 from the database = 500 just worked out).</summary>
    private static bool Same(CustomerPoVersionDto x, CustomerPoVersionDto y) =>
        x.CustomerPoNo == y.CustomerPoNo && x.PoDate == y.PoDate && x.DeliveryDate == y.DeliveryDate && x.Remarks == y.Remarks
        && x.Lines.SequenceEqual(y.Lines);

    private static CustomerPoVersionDto Parse(string json) => JsonSerializer.Deserialize<CustomerPoVersionDto>(json)!;

    private async Task<Dictionary<Guid, Product>> ValidateAsync(Guid? id, UpsertCustomerPoRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.CustomerPoNo)) throw new DomainException("Enter the customer's P.O. number.");
        if (req.Lines.Count == 0) throw new DomainException("Add at least one item.");
        if (req.Lines.GroupBy(l => l.ProductId).Any(g => g.Count() > 1)) throw new DomainException("Each item can appear only once.");
        var poDate = req.PoDate ?? Today;
        if (poDate > Today) throw new DomainException("P.O. date can't be in the future.");
        if (req.DeliveryDate is { } d && d < poDate) throw new DomainException("Delivery date can't be before the P.O. date.");
        if (!await db.Customers.AnyAsync(c => c.Id == req.CustomerId, ct)) throw new NotFoundException("Customer not found.");

        var poNo = req.CustomerPoNo.Trim();
        if (await db.CustomerPos.AnyAsync(p => p.CustomerId == req.CustomerId && p.CustomerPoNo == poNo
                                               && p.Status != CustomerPoStatus.Cancelled && p.Id != id, ct))
            throw new ConflictException($"P.O. {poNo} of this customer is already entered.");

        var ids = req.Lines.Select(l => l.ProductId).ToList();
        var products = await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        if (products.Count != ids.Count) throw new NotFoundException("One or more items not found.");
        // An amendment may keep an item that has since been made inactive; new lines (and drafts) need active items.
        var onConfirmedPo = id is { } poId
            ? await db.CustomerPos.Where(p => p.Id == poId && p.Status == CustomerPoStatus.Confirmed)
                .SelectMany(p => p.Lines.Select(l => l.ProductId)).ToListAsync(ct)
            : [];
        if (products.Values.FirstOrDefault(p => !p.IsActive && !onConfirmedPo.Contains(p.Id)) is { } inactive)
            throw new DomainException($"Item {inactive.Sku} is inactive.");
        return products;
    }

    private static CustomerPoDto ToDto(CustomerPo p, string? approvedBy, IReadOnlyList<DocumentLinkDto> wos,
        IReadOnlyList<DocumentLinkDto> invoices, IReadOnlyList<DocumentLinkDto> challans, IReadOnlySet<Guid> linesWithDocuments) =>
        new(p.Id, p.Number, p.CustomerId, p.Customer!.Name, p.CustomerPoNo, p.PoDate, p.DeliveryDate, p.Status, p.ApprovalStatus,
            approvedBy, p.ApprovedAt, p.ApprovalRemarks, p.Remarks,
            p.SubTotal, p.TaxTotal, p.GrandTotal, p.CreatedAt, p.ConfirmedAt, p.CompletedAt, p.CancelledAt,
            p.Lines.OrderBy(l => l.LineNo).Select(l => new CustomerPoLineDto(l.Id, l.LineNo, l.ProductId, l.Product!.Sku, l.Product.Name,
                l.Product.Uom?.Code, l.Product.HsnCode, l.Quantity, l.Rate, l.TaxRate, l.Amount, l.TaxAmount, l.ProducedQty, l.InvoicedQty,
                Math.Max(0, l.Quantity - l.ProducedQty), l.Quantity - l.InvoicedQty, l.Product.StockQuantity, l.DispatchedQty,
                l.Quantity - l.DispatchedQty, linesWithDocuments.Contains(l.Id))).ToList(),
            wos, invoices, p.QuotationId, p.Quotation?.Number, challans);
}
