using System.Text.Json.Nodes;
using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface IGstDocumentService
{
    Task<InvoiceGstDto> GetAsync(Guid invoiceId, CancellationToken ct);
    Task<InvoiceGstDto> GenerateEInvoiceAsync(Guid invoiceId, CancellationToken ct);
    Task<InvoiceGstDto> GenerateEWayBillAsync(Guid invoiceId, GenerateEWayBillRequest req, CancellationToken ct);
    Task<InvoiceGstDto> CancelAsync(Guid invoiceId, string kind, CancelGstDocumentRequest req, CancellationToken ct);
    Task SaveTokenAsync(string token, CancellationToken ct);
    Task DeleteTokenAsync(CancellationToken ct);
}

/// <summary>
/// E-invoice (IRN) and e-way bill of an issued sales invoice, registered through the organization's GST Suvidha Provider.
/// The row is written as Pending and committed under the invoice lock before the provider is called (never inside the
/// transaction): a lost answer stays visible and is settled by sending it again, and the invoice can't be cancelled meanwhile.
/// Registering needs the plan feature; reading and cancelling don't, since a legal document must stay manageable after a plan ends.
/// </summary>
public sealed class GstDocumentService(ErpDbContext db, ITenantContext tenant, IGspClient gsp, GspTokenProtector protector,
    IBillingService plans, TimeProvider clock) : IGstDocumentService
{
    /// <summary>Longer than the HTTP timeout, so a second try never overlaps the first.</summary>
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan CancelWindow = TimeSpan.FromHours(24);
    private static readonly string[] Reasons = ["Duplicate", "Data entry mistake", "Order cancelled", "Others"];

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<InvoiceGstDto> GetAsync(Guid invoiceId, CancellationToken ct)
    {
        var inv = await db.SalesInvoices.AsNoTracking().FirstOrDefaultAsync(i => i.Id == invoiceId, ct) ?? throw new NotFoundException("Invoice not found.");
        var unlocked = await plans.UnlockedAsync(ct);
        var ready = gsp.IsConfigured && (gsp.IsSimulated || await db.GspConnections.AnyAsync(ct));
        var (irn, ewb) = await LatestAsync(db, invoiceId, ct);
        return new InvoiceGstDto(unlocked.Contains(PlanFeature.EInvoice), unlocked.Contains(PlanFeature.EWayBill), ready, gsp.IsTest,
            GstPayloads.NeedsDeliveryPlace(inv), irn, ewb);
    }

    /// <summary>The newest e-invoice and e-way bill of an invoice, whatever their status.</summary>
    internal static async Task<(GstDocumentDto? EInvoice, GstDocumentDto? EWayBill)> LatestAsync(ErpDbContext db, Guid invoiceId, CancellationToken ct)
    {
        var rows = await db.GstDocuments.AsNoTracking().Where(d => d.SalesInvoiceId == invoiceId).OrderByDescending(d => d.CreatedAt).ToListAsync(ct);
        GstDocumentDto? Of(string kind) => rows.FirstOrDefault(d => d.Kind == kind) is { } d
            ? new GstDocumentDto(d.Id, d.Kind, d.Status, d.Number, d.AckNo, d.RegisteredAt, d.ValidUntil, d.SignedQr, d.Transport, d.Error,
                d.IsTest, d.CancelledAt, d.CancelReason)
            : null;
        return (Of(GstDocumentKind.EInvoice), Of(GstDocumentKind.EWayBill));
    }

    public Task<InvoiceGstDto> GenerateEInvoiceAsync(Guid invoiceId, CancellationToken ct) =>
        RegisterAsync(invoiceId, GstDocumentKind.EInvoice, PlanFeature.EInvoice, null,
            (inv, co, customer, _) => (GstPayloads.Invoice(inv, co, customer), false), ct);

    public Task<InvoiceGstDto> GenerateEWayBillAsync(Guid invoiceId, GenerateEWayBillRequest req, CancellationToken ct) =>
        RegisterAsync(invoiceId, GstDocumentKind.EWayBill, PlanFeature.EWayBill, GstPayloads.Describe(req),
            (inv, co, customer, irn) => irn is null
                ? (GstPayloads.EWayBill(req, inv, co, customer), false)
                : (GstPayloads.EWayBillByIrn(irn, req, inv), true), ct);

    private async Task<InvoiceGstDto> RegisterAsync(Guid invoiceId, string kind, string feature, string? transport,
        Func<SalesInvoice, CompanyDto, Customer, string?, (JsonObject Body, bool ByIrn)> build, CancellationToken ct)
    {
        await plans.EnsureAsync(feature, ct);
        var company = await CompanyAsync(ct);
        // Checked before a Pending row exists: an e-way bill by IRN never reads the seller, and a row committed before a crash
        // would block the invoice's cancel.
        var gstin = company.TaxId?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(gstin)) throw new DomainException("Enter your company's 15-character GSTIN in Settings › Company first.");
        var token = await TokenAsync(ct);

        var (docId, body, byIrn, retried) = await db.InTransactionAsync(async () =>
        {
            var inv = await db.LockAsync<SalesInvoice>("sales_invoices", invoiceId, "Invoice not found.", ct);
            if (inv.Status != DocStatus.Submitted) throw new DomainException("Issue the invoice first.");
            var docs = await db.GstDocuments.Where(d => d.SalesInvoiceId == invoiceId).ToListAsync(ct);
            var irn = docs.FirstOrDefault(d => d.Kind == GstDocumentKind.EInvoice && GstDocumentStatus.Live.Contains(d.Status));
            var live = docs.FirstOrDefault(d => d.Kind == kind && GstDocumentStatus.Live.Contains(d.Status));
            if (live?.Status == GstDocumentStatus.Generated) throw new DomainException($"This invoice already has an {kind.ToLowerInvariant()}.");
            if (live is not null && live.RequestedAt > Now - RetryAfter)
                throw new ConflictException("It was sent a moment ago. Wait a minute and a half before trying again.");
            if (kind == GstDocumentKind.EInvoice && docs.Any(d => d.Kind == kind && d.Status == GstDocumentStatus.Cancelled))
                throw new DomainException("The portal never accepts an invoice number again after its e-invoice was cancelled. Cancel this invoice and make a new one.");
            if (kind == GstDocumentKind.EWayBill && irn?.Status == GstDocumentStatus.Pending)
                throw new DomainException("The e-invoice is still waiting for its answer: settle that first.");
            if (kind == GstDocumentKind.EInvoice && irn is null
                && docs.Any(d => d.Kind == GstDocumentKind.EWayBill && GstDocumentStatus.Live.Contains(d.Status) && d.Status == GstDocumentStatus.Pending))
                throw new DomainException("The e-way bill is still waiting for its answer: settle that first.");

            await db.Entry(inv).Collection(x => x.Lines).Query().Include(l => l.Product!).ThenInclude(p => p.Uom).LoadAsync(ct);
            var customer = await db.Customers.AsNoTracking().SingleAsync(c => c.Id == inv.CustomerId, ct);
            var (payload, isByIrn) = build(inv, company, customer, irn?.Number);

            var doc = live;
            if (doc is null)
                db.GstDocuments.Add(doc = new GstDocument { SalesInvoiceId = invoiceId, Kind = kind, CreatedByUserId = tenant.UserId, CreatedAt = Now });
            (doc.RequestedAt, doc.IsTest, doc.Transport, doc.Error) = (Now, gsp.IsTest, transport is { Length: > 300 } ? transport[..300] : transport, null);
            await db.SaveChangesAsync(ct);
            return (doc.Id, payload, isByIrn, live is not null);
        }, ct);

        var caller = new GspCaller(token, gstin);
        GspResult? result = null;
        string? error = null;
        var refused = false;
        try
        {
            result = kind == GstDocumentKind.EInvoice ? await gsp.GenerateIrnAsync(caller, body) : await gsp.GenerateEWayBillAsync(caller, body, byIrn);
        }
        catch (GspRejectedException e) when (retried && Mentions(e.Message, "duplicate", "already"))
        {
            // "Duplicate" on a second try means the first one did arrive. With its number the document is ours; without it,
            // asking again would only get the same answer, so the row is given up rather than left Pending for good.
            if (e.Existing is not null) result = e.Existing;
            else
            {
                refused = true;
                error = $"The portal says this {kind.ToLowerInvariant()} was registered already, but didn't send its number: "
                        + "look it up on the GST portal before you cancel the invoice or register it again. (" + e.Message + ")";
            }
        }
        catch (GspRejectedException e)
        {
            refused = true;
            error = e.Message;
        }
        catch (GspUnknownException e)
        {
            error = $"{e.Message} The document may have been registered all the same. Wait a minute and a half, then try again.";
        }

        // The answer is kept even if the browser has gone.
        await db.InTransactionAsync(async () =>
        {
            var doc = await db.GstDocuments.SingleAsync(d => d.Id == docId, CancellationToken.None);
            if (result is not null)
            {
                (doc.Status, doc.Number, doc.AckNo) = (GstDocumentStatus.Generated, result.Number, result.AckNo);
                (doc.RegisteredAt, doc.ValidUntil, doc.SignedQr) = (result.RegisteredAt ?? Now, result.ValidUntil, result.SignedQr);
            }
            else
            {
                doc.Error = error!.Length > 1000 ? error[..1000] : error;
                if (refused) doc.Status = GstDocumentStatus.Failed;
            }
            await db.SaveChangesAsync(CancellationToken.None);
            return true;
        }, CancellationToken.None);
        if (refused) throw new DomainException(error!);
        return await GetAsync(invoiceId, ct);
    }

    public async Task<InvoiceGstDto> CancelAsync(Guid invoiceId, string kind, CancelGstDocumentRequest req, CancellationToken ct)
    {
        var reason = Array.IndexOf(Reasons, req.Reason) + 1;
        if (reason == 0) throw new DomainException("Reason is Duplicate, Data entry mistake, Order cancelled or Others.");
        var company = await CompanyAsync(ct);
        var caller = new GspCaller(await TokenAsync(ct), company.TaxId?.Trim().ToUpperInvariant() ?? "");
        var remarks = req.Remarks.Trim();
        var why = $"{req.Reason}: {remarks}";

        // The invoice lock is held until the provider has answered and the row says Cancelled: otherwise an e-way bill registered
        // by IRN in the meantime would outlive the e-invoice it belongs to. Cancels are rare and the call times out, so the wait is
        // bounded. Not cancelled with the request: once the portal has cancelled, the row must say so (a retry sees "already").
        await db.InTransactionAsync(async () =>
        {
            await db.LockAsync<SalesInvoice>("sales_invoices", invoiceId, "Invoice not found.", CancellationToken.None);
            var docs = await db.GstDocuments.AsNoTracking().Where(d => d.SalesInvoiceId == invoiceId && GstDocumentStatus.Live.Contains(d.Status))
                .ToListAsync(CancellationToken.None);
            var doc = docs.FirstOrDefault(d => d.Kind == kind && d.Status == GstDocumentStatus.Generated)
                      ?? throw new NotFoundException($"This invoice has no {kind.ToLowerInvariant()} to cancel.");
            if (kind == GstDocumentKind.EInvoice && docs.Any(d => d.Kind == GstDocumentKind.EWayBill))
                throw new DomainException("Cancel the e-way bill first.");
            if (doc.RegisteredAt < Now - CancelWindow)
                throw new DomainException(kind == GstDocumentKind.EInvoice
                    ? "The portal only cancels an e-invoice within 24 hours. Raise a credit note instead."
                    : "The portal only cancels an e-way bill within 24 hours.");
            try
            {
                if (kind == GstDocumentKind.EInvoice) await gsp.CancelIrnAsync(caller, doc.Number!, reason, remarks);
                else await gsp.CancelEWayBillAsync(caller, doc.Number!, reason, remarks);
            }
            // An earlier try whose answer was lost: what we want has already happened.
            catch (GspRejectedException e) when (Mentions(e.Message, "already cancel", "already been cancel")) { }
            catch (GspRejectedException e) { throw new DomainException(e.Message); }
            catch (GspUnknownException e) { throw new DomainException($"{e.Message} It may have been cancelled all the same. Try again in a minute."); }

            await db.GstDocuments.Where(d => d.Id == doc.Id).ExecuteUpdateAsync(s => s
                .SetProperty(d => d.Status, GstDocumentStatus.Cancelled).SetProperty(d => d.CancelledAt, Now)
                .SetProperty(d => d.CancelReason, why), CancellationToken.None);
            return true;
        }, CancellationToken.None);
        return await GetAsync(invoiceId, ct);
    }

    private static bool Mentions(string text, params string[] words) => words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));

    private Task<CompanyDto> CompanyAsync(CancellationToken ct) =>
        db.Organizations.AsNoTracking().Where(o => o.Id == tenant.OrganizationId)
            .Select(o => new CompanyDto(o.Name, o.Address, o.State, o.Phone, o.Email, o.TaxId, o.City, o.PostalCode)).SingleAsync(ct);

    private async Task<string> TokenAsync(CancellationToken ct)
    {
        if (!gsp.IsConfigured) throw new DomainException("The GST provider is not set up on this server yet.");
        if (gsp.IsSimulated) return "";
        var row = await db.GspConnections.AsNoTracking().FirstOrDefaultAsync(ct)
                  ?? throw new DomainException("Connect your GST provider account in Settings › Plan & billing first.");
        return protector.Unprotect(row.TokenEncrypted, tenant.OrganizationId)
               ?? throw new DomainException("The saved GST provider token can't be read any more. Enter it again in Settings › Plan & billing.");
    }

    public async Task SaveTokenAsync(string token, CancellationToken ct)
    {
        token = token.Trim();
        if (token.Any(c => c is < '!' or > '~')) throw new DomainException("The token has characters that can't be part of it. Copy it again.");
        var row = await db.GspConnections.FirstOrDefaultAsync(ct);
        if (row is null) db.GspConnections.Add(row = new GspConnection());
        (row.TokenEncrypted, row.UpdatedByUserId, row.UpdatedAt) = (protector.Protect(token, tenant.OrganizationId), tenant.UserId, Now);
        await db.SaveChangesAsync(ct);
    }

    public Task DeleteTokenAsync(CancellationToken ct) => db.GspConnections.ExecuteDeleteAsync(ct);
}
