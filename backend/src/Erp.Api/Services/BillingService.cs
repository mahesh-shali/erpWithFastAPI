using Erp.Api.Contracts;
using Erp.Api.Data;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

public interface IBillingService
{
    /// <summary>The features the organization's paid plans unlock right now.</summary>
    Task<IReadOnlySet<string>> UnlockedAsync(CancellationToken ct);
    /// <summary>Throws <see cref="PlanRequiredException"/> (402) unless the plan includes the feature.</summary>
    Task EnsureAsync(string feature, CancellationToken ct);
    Task<BillingDto> GetAsync(CancellationToken ct);
    /// <summary>Starts (or picks up) a payment; the answer carries the address of the payment page.</summary>
    Task<PlanPaymentDto> CheckoutAsync(CheckoutRequest req, CancellationToken ct);
    /// <summary>Asks the provider what became of the payment and unlocks the plan when it is paid.</summary>
    Task<PlanPaymentDto> SyncAsync(Guid id, CancellationToken ct);
    /// <summary>Test mode only: ends every plan now, so the organization is on Free again. Refused with live keys.</summary>
    Task<BillingDto> EndTestPlansAsync(CancellationToken ct);
    /// <summary>The same for a webhook, which has no signed-in user. Unknown links are ignored.</summary>
    Task SettleLinkAsync(string providerLinkId, CancellationToken ct);
}

/// <summary>
/// Free / Pro / Pro Max. Only the payment provider's own answer (asked server to server) turns a payment into a plan: neither
/// what the browser brings back nor the webhook's content is believed.
/// </summary>
public sealed class BillingService(ErpDbContext db, ITenantContext tenant, IPaymentGateway gateway, BillingOptions options, IGspClient gsp,
    TimeProvider clock, ILogger<BillingService> log) : IBillingService
{
    private static readonly TimeSpan LinkLifetime = TimeSpan.FromHours(1);
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private static readonly Dictionary<string, string> FeatureNames = new()
    {
        [PlanFeature.EWayBill] = "E-way bills", [PlanFeature.EInvoice] = "E-invoices", [PlanFeature.Gstr1] = "GSTR-1",
        [PlanFeature.TallyUpload] = "Tally upload", [PlanFeature.BankTransactions] = "Bank transactions",
    };

    private IQueryable<PlanPayment> ActivePlans()
    {
        var now = Now;
        return db.PlanPayments.AsNoTracking().Where(p => p.Status == PlanPaymentStatus.Paid && p.PeriodStart <= now && p.PeriodEnd > now);
    }

    public async Task<IReadOnlySet<string>> UnlockedAsync(CancellationToken ct) => Unlocked(await ActivePlans().ToListAsync(ct));

    private static HashSet<string> Unlocked(IEnumerable<PlanPayment> active) =>
        active.SelectMany(p => PlanBundle.Unlocks(p.Plan, p.Bundle)).ToHashSet();

    public async Task EnsureAsync(string feature, CancellationToken ct)
    {
        if (!(await UnlockedAsync(ct)).Contains(feature))
            throw new PlanRequiredException($"{FeatureNames[feature]} are not part of your plan. An administrator can upgrade in Settings › Plan & billing.");
    }

    public async Task<BillingDto> GetAsync(CancellationToken ct)
    {
        var active = await ActivePlans().OrderBy(p => p.PeriodEnd).ToListAsync(ct);
        var unlocked = Unlocked(active);
        var plan = active.Any(p => p.Plan == PlanCode.ProMax) ? PlanCode.ProMax : active.Count > 0 ? PlanCode.Pro : PlanCode.Free;
        // A renewal paid early starts when the running period ends: show the end of the last one.
        DateTime? until = plan == PlanCode.Free ? null
            : await db.PlanPayments.Where(p => p.Status == PlanPaymentStatus.Paid && p.Plan == plan).MaxAsync(p => p.PeriodEnd, ct);
        var payments = await db.PlanPayments.AsNoTracking().OrderByDescending(p => p.CreatedAt).Take(24).ToListAsync(ct);
        var token = await db.GspConnections.AsNoTracking().Select(c => (DateTime?)c.UpdatedAt).FirstOrDefaultAsync(ct);
        return new BillingDto(plan, until, options.PeriodDays, options.GstPercent, gateway.IsReady, gateway.IsTest, gateway.Name,
            PlanFeature.All.Select(f => new PlanFeatureDto(f, PlanFeature.Available.Contains(f), unlocked.Contains(f))).ToList(),
            PlanBundle.Features.Select(b => new PlanBundleDto(b.Key, b.Value, PlanBundle.IsAvailable(b.Key))).ToList(),
            PlanCode.Paid.Select(Offer).ToList(),
            active.Select(p => new ActivePlanDto(p.Plan, p.Bundle, p.PeriodStart!.Value, p.PeriodEnd!.Value)).ToList(),
            payments.Select(ToDto).ToList(),
            new GspStatusDto(gsp.IsConfigured, gsp.IsTest, gsp.IsSimulated, token is not null, token));
    }

    private PlanOfferDto Offer(string plan)
    {
        var amount = Money.R2(plan == PlanCode.ProMax ? options.ProMaxPrice : options.ProPrice);
        var tax = Money.R2(amount * options.GstPercent / 100);
        return new PlanOfferDto(plan, amount, tax, amount + tax);
    }

    public async Task<PlanPaymentDto> CheckoutAsync(CheckoutRequest req, CancellationToken ct)
    {
        if (!gateway.IsReady) throw new DomainException("Payments are not set up on this server yet.");
        if (!PlanCode.Paid.Contains(req.Plan)) throw new DomainException("Choose Pro or Pro Max.");
        var bundle = req.Plan == PlanCode.Pro ? req.Bundle : null;
        if (req.Plan == PlanCode.Pro)
        {
            if (bundle is null || !PlanBundle.Features.ContainsKey(bundle)) throw new DomainException("Choose what Pro should include.");
            if (!PlanBundle.IsAvailable(bundle)) throw new DomainException("This option is coming soon and can't be bought yet.");
        }

        // A page opened earlier may have been paid: settle it first, so nobody pays twice.
        var waiting = await db.PlanPayments.AsNoTracking().Where(p => p.Status == PlanPaymentStatus.Created && p.ProviderLinkId != null)
            .ToListAsync(ct);
        foreach (var w in waiting)
        {
            try { await SettleAsync(w, ct); }
            // A page that can still be paid and can't be checked stops the checkout (it may be paid). One whose time is over is
            // taken out of this loop, or a link the provider no longer knows (e.g. made with test keys) would block every checkout.
            // It stays settleable: a late webhook or "check payment" still turns it Paid.
            catch (PaymentGatewayException e) when (w.ExpiresAt < Now)
            {
                log.LogWarning(e, "Payment {Id} can't be checked with the provider and its page has expired: marked Expired", w.Id);
                await db.PlanPayments.Where(p => p.Id == w.Id && p.Status == PlanPaymentStatus.Created)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, PlanPaymentStatus.Expired), ct);
            }
        }

        var active = await ActivePlans().ToListAsync(ct);
        if (req.Plan == PlanCode.Pro && active.Any(p => p.Plan == PlanCode.ProMax))
            throw new DomainException("Pro Max already includes everything in Pro.");
        if (req.Plan == PlanCode.Pro && active.FirstOrDefault(p => p.Bundle != bundle) is { } other)
            throw new DomainException($"Your Pro plan has another option until {other.PeriodEnd!.Value.AddMinutes(330):dd MMM yyyy}. "
                                      + "Change it after that, or take Pro Max for everything.");

        var offer = Offer(req.Plan);
        var now = Now;
        var open = await db.PlanPayments.AsNoTracking().FirstOrDefaultAsync(p => p.Status == PlanPaymentStatus.Created && p.PaymentUrl != null
            && p.ExpiresAt > now && p.Plan == req.Plan && p.Bundle == bundle && p.Total == offer.Total && p.PeriodDays == options.PeriodDays && p.Provider == gateway.Name, ct);
        if (open is not null) return ToDto(open);

        var payment = new PlanPayment
        {
            Plan = req.Plan, Bundle = bundle, Amount = offer.Amount, TaxAmount = offer.TaxAmount, Total = offer.Total,
            PeriodDays = options.PeriodDays, Provider = gateway.Name, CreatedByUserId = tenant.UserId, CreatedAt = Now, ExpiresAt = Now + LinkLifetime,
        };
        db.PlanPayments.Add(payment);
        await db.SaveChangesAsync(ct);
        try
        {
            var link = await gateway.CreateLinkAsync(payment.Id, payment.Total,
                $"ERP {(req.Plan == PlanCode.ProMax ? "Pro Max" : "Pro")} plan, {options.PeriodDays} days",
                $"{options.AppUrl}/settings/billing?payment={payment.Id}", new DateTimeOffset(payment.ExpiresAt.Value, TimeSpan.Zero), ct);
            (payment.ProviderLinkId, payment.PaymentUrl) = (link.Id, link.Url);
        }
        catch
        {
            payment.Status = PlanPaymentStatus.Expired; // nobody was given the address of a page, so it can't be paid
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        await db.SaveChangesAsync(CancellationToken.None);
        return ToDto(payment);
    }

    public async Task<PlanPaymentDto> SyncAsync(Guid id, CancellationToken ct)
    {
        var p = await db.PlanPayments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Payment not found.");
        return ToDto(await SettleAsync(p, ct));
    }

    public async Task<BillingDto> EndTestPlansAsync(CancellationToken ct)
    {
        if (!gateway.IsTest) throw new DomainException("Plans can only be ended early in test mode.");
        await db.InTransactionAsync(async () =>
        {
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM organizations WHERE id = {tenant.OrganizationId} FOR UPDATE", ct);
            // The payments stay in the list. A renewal that hasn't begun ends too; a period can't be empty (check constraint).
            var now = Now;
            var justBefore = now.AddSeconds(-1);
            await db.PlanPayments.Where(p => p.Status == PlanPaymentStatus.Paid && p.PeriodEnd > now).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.PeriodStart, p => p.PeriodStart < justBefore ? p.PeriodStart : justBefore).SetProperty(p => p.PeriodEnd, now), ct);
            return true;
        }, ct);
        return await GetAsync(ct);
    }

    public async Task SettleLinkAsync(string providerLinkId, CancellationToken ct)
    {
        // No tenant in a webhook: the link id, unique and issued to us, finds the row.
        var p = await db.PlanPayments.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(x => x.ProviderLinkId == providerLinkId, ct);
        if (p is not null) await SettleAsync(p, ct);
    }

    private async Task<PlanPayment> SettleAsync(PlanPayment p, CancellationToken ct)
    {
        // Expired rows are asked again too: a payment can land in the last second.
        if (p.Status == PlanPaymentStatus.Paid || p.ProviderLinkId is null || p.Provider != gateway.Name || !gateway.IsReady) return p;
        var state = await gateway.GetLinkAsync(p.ProviderLinkId, ct);
        return await db.InTransactionAsync(async () =>
        {
            // One settlement at a time per organization, so two renewals queue up behind each other instead of overlapping.
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM organizations WHERE id = {p.OrganizationId} FOR UPDATE", ct);
            var row = await db.PlanPayments.IgnoreQueryFilters().SingleAsync(x => x.Id == p.Id, ct);
            if (row.Status == PlanPaymentStatus.Paid) return row;
            switch (state.Status)
            {
                case "paid" when state.AmountPaidPaise == RazorpayGateway.ToPaise(row.Total) && state.Currency == "INR"
                                 && state.ReferenceId == row.Id.ToString("N"):
                    var now = Now;
                    // Renewing the same plan adds to the end of what is already paid; another plan starts at once.
                    var paidUntil = await db.PlanPayments.IgnoreQueryFilters()
                        .Where(x => x.OrganizationId == row.OrganizationId && x.Status == PlanPaymentStatus.Paid && x.Plan == row.Plan && x.Bundle == row.Bundle)
                        .MaxAsync(x => x.PeriodEnd, ct);
                    (row.Status, row.PaidAt, row.ProviderPaymentId) = (PlanPaymentStatus.Paid, now, state.PaymentId);
                    row.PeriodStart = paidUntil > now ? paidUntil : now;
                    row.PeriodEnd = row.PeriodStart.Value.AddDays(row.PeriodDays);
                    log.LogInformation("Plan {Plan} paid by organization {Org}: {Payment}", row.Plan, row.OrganizationId, state.PaymentId);
                    break;
                case "paid":
                    log.LogError("Payment link {Link} is paid but its amount or reference doesn't match payment {Id}", row.ProviderLinkId, row.Id);
                    break;
                case "expired" or "cancelled":
                    row.Status = PlanPaymentStatus.Expired;
                    break;
            }
            await db.SaveChangesAsync(ct);
            return row;
        }, ct);
    }

    private static PlanPaymentDto ToDto(PlanPayment p) => new(p.Id, p.Plan, p.Bundle, p.Amount, p.TaxAmount, p.Total, p.Status,
        p.Status == PlanPaymentStatus.Created ? p.PaymentUrl : null, p.ProviderPaymentId, p.CreatedAt, p.PaidAt, p.PeriodStart, p.PeriodEnd);
}
