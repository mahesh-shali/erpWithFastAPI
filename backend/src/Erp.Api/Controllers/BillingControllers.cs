using System.Text.Json;
using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

/// <summary>Settings › Plan &amp; billing: the organization's plan, its payments and its GST provider login. SuperAdmin and Admin only.</summary>
[ApiController]
[Route("api/billing")]
[Authorize(Roles = $"{Roles.SuperAdmin},{Roles.Admin}")]
public class BillingController(IBillingService billing, IGstDocumentService gst) : ControllerBase
{
    [HttpGet]
    public Task<BillingDto> Get(CancellationToken ct) => billing.GetAsync(ct);

    /// <summary>Starts a payment. The answer's paymentUrl is the provider's page; the plan starts once that is paid.</summary>
    [HttpPost("checkout")]
    public Task<PlanPaymentDto> Checkout(CheckoutRequest req, CancellationToken ct) => billing.CheckoutAsync(req, ct);

    /// <summary>Asks the provider whether the payment was made.</summary>
    [HttpPost("payments/{id:guid}/sync")]
    public Task<PlanPaymentDto> Sync(Guid id, CancellationToken ct) => billing.SyncAsync(id, ct);

    /// <summary>Back to Free, to compare the plans. Only with simulated payments or the provider's test keys.</summary>
    [HttpPost("test/end-plans")]
    public Task<BillingDto> EndTestPlans(CancellationToken ct) => billing.EndTestPlansAsync(ct);

    [HttpPut("gsp-token")]
    public async Task<IActionResult> SaveToken(SaveGspTokenRequest req, CancellationToken ct) { await gst.SaveTokenAsync(req.Token, ct); return NoContent(); }

    [HttpDelete("gsp-token")]
    public async Task<IActionResult> DeleteToken(CancellationToken ct) { await gst.DeleteTokenAsync(ct); return NoContent(); }
}

/// <summary>
/// Razorpay's webhook (events payment_link.paid / expired / cancelled): settles a payment when nobody came back to the app.
/// The signature proves the sender; the payment itself is then asked from Razorpay, so a replayed message changes nothing.
/// </summary>
[ApiController]
[Route("api/billing/webhook")]
[AllowAnonymous]
public class BillingWebhookController(IBillingService billing, BillingOptions options) : ControllerBase
{
    [HttpPost, RequestSizeLimit(256 * 1024)]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        if (options.RazorpayWebhookSecret.Length == 0) return NotFound();
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        var body = buffer.ToArray(); // the signature covers the raw bytes
        if (!RazorpayGateway.SignatureMatches(body, Request.Headers["X-Razorpay-Signature"], options.RazorpayWebhookSecret)) return Unauthorized();
        string? link = null;
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.TryGetProperty("payload", out var p) && p.TryGetProperty("payment_link", out var l)
                && l.TryGetProperty("entity", out var e) && e.TryGetProperty("id", out var id))
                link = id.GetString();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return BadRequest(); }
        if (link is not null) await billing.SettleLinkAsync(link, ct);
        return Ok();
    }
}

/// <summary>The E-Invoice and E-Way Bill buttons of a sales invoice. Generating also needs the plan (402 without).</summary>
[ApiController]
[Route("api/sales-invoices/{id:guid}")]
public class InvoiceGstController(IGstDocumentService gst) : ControllerBase
{
    [HttpGet("gst"), RequirePage(PageKeys.SalesInvoices)]
    public Task<InvoiceGstDto> Get(Guid id, CancellationToken ct) => gst.GetAsync(id, ct);

    [HttpPost("e-invoice"), RequirePage(PageKeys.SalesInvoices, PageAction.Update)]
    public Task<InvoiceGstDto> EInvoice(Guid id, CancellationToken ct) => gst.GenerateEInvoiceAsync(id, ct);

    [HttpPost("e-invoice/cancel"), RequirePage(PageKeys.SalesInvoices, PageAction.Delete)]
    public Task<InvoiceGstDto> CancelEInvoice(Guid id, CancelGstDocumentRequest req, CancellationToken ct) =>
        gst.CancelAsync(id, GstDocumentKind.EInvoice, req, ct);

    [HttpPost("eway-bill"), RequirePage(PageKeys.SalesInvoices, PageAction.Update)]
    public Task<InvoiceGstDto> EWayBill(Guid id, GenerateEWayBillRequest req, CancellationToken ct) => gst.GenerateEWayBillAsync(id, req, ct);

    [HttpPost("eway-bill/cancel"), RequirePage(PageKeys.SalesInvoices, PageAction.Delete)]
    public Task<InvoiceGstDto> CancelEWayBill(Guid id, CancelGstDocumentRequest req, CancellationToken ct) =>
        gst.CancelAsync(id, GstDocumentKind.EWayBill, req, ct);
}
