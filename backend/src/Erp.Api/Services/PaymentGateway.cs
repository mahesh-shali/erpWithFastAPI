using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Erp.Api.Services;

/// <summary>Plan prices and the Razorpay account that collects them (README § Plans and payments).</summary>
public sealed class BillingOptions
{
    /// <summary>Per period, before GST.</summary>
    public decimal ProPrice { get; set; } = 999m;
    public decimal ProMaxPrice { get; set; } = 2499m;
    public decimal GstPercent { get; set; } = 18m;
    public int PeriodDays { get; set; } = 30;
    /// <summary>Public address of the web app, where the payment page sends people back (default: the first CORS origin).</summary>
    public string AppUrl { get; set; } = "";
    public string RazorpayKeyId { get; set; } = "";
    public string RazorpayKeySecret { get; set; } = "";
    public string RazorpayWebhookSecret { get; set; } = "";

    public bool HasKeys => RazorpayKeyId.Length > 0 && RazorpayKeySecret.Length > 0;
    public bool UsesTestKeys => RazorpayKeyId.StartsWith("rzp_test_", StringComparison.Ordinal);
    /// <summary>RAZORPAY_ALLOW_TEST_KEYS=true: a demo deployment may run Production on test keys. Anyone can then get a paid
    /// plan with Razorpay's test details, so it's for sites without real customers; off, Production refuses test keys.</summary>
    public bool AllowTestKeysInProduction { get; set; }

    public static BillingOptions FromConfiguration(IConfiguration cfg)
    {
        var o = cfg.GetSection("Billing").Get<BillingOptions>() ?? new BillingOptions();
        o.RazorpayKeyId = (cfg["RAZORPAY_KEY_ID"] ?? o.RazorpayKeyId).Trim();
        o.RazorpayKeySecret = (cfg["RAZORPAY_KEY_SECRET"] ?? o.RazorpayKeySecret).Trim();
        o.RazorpayWebhookSecret = (cfg["RAZORPAY_WEBHOOK_SECRET"] ?? o.RazorpayWebhookSecret).Trim();
        if (cfg["RAZORPAY_ALLOW_TEST_KEYS"] is { } allow) o.AllowTestKeysInProduction = string.Equals(allow.Trim(), "true", StringComparison.OrdinalIgnoreCase);
        var app = new[] { cfg["APP_URL"], o.AppUrl, cfg["Cors:Origins:0"], "http://localhost:5173" }.First(u => !string.IsNullOrWhiteSpace(u))!;
        o.AppUrl = app.Split(',')[0].Trim().TrimEnd('/');
        if (o.ProPrice <= 0 || o.ProMaxPrice <= 0 || o.PeriodDays <= 0 || o.GstPercent < 0)
            throw new InvalidOperationException("Billing prices and PeriodDays must be more than zero.");
        return o;
    }
}

public sealed record PaymentLink(string Id, string Url);

/// <param name="Status">created, partially_paid, paid, expired or cancelled.</param>
public sealed record PaymentLinkState(string Status, long AmountPaidPaise, string Currency, string? ReferenceId, string? PaymentId);

/// <summary>The payment provider could not be reached or refused the request (502).</summary>
public sealed class PaymentGatewayException(string message, Exception? inner = null) : Exception(message, inner);

public interface IPaymentGateway
{
    string Name { get; }
    bool IsReady { get; }
    /// <summary>No money moves: simulated, or the provider's test keys.</summary>
    bool IsTest { get; }
    Task<PaymentLink> CreateLinkAsync(Guid reference, decimal total, string description, string returnUrl, DateTimeOffset expiresAt, CancellationToken ct);
    Task<PaymentLinkState> GetLinkAsync(string linkId, CancellationToken ct);
}

/// <summary>
/// Razorpay Payment Links: the customer pays on Razorpay's own page. No Razorpay script runs inside the ERP (the CSP stays
/// 'self'), no card data comes near it, and the desktop app can open the page in the browser.
/// </summary>
public sealed class RazorpayGateway : IPaymentGateway
{
    private readonly HttpClient _http;
    private readonly BillingOptions _options;
    private readonly ILogger<RazorpayGateway> _log;

    public RazorpayGateway(HttpClient http, BillingOptions options, ILogger<RazorpayGateway> log)
    {
        (_http, _options, _log) = (http, options, log);
        http.BaseAddress = new Uri("https://api.razorpay.com/v1/");
        http.Timeout = TimeSpan.FromSeconds(20);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{options.RazorpayKeyId}:{options.RazorpayKeySecret}")));
    }

    public string Name => "Razorpay";
    public bool IsReady => _options.HasKeys;
    public bool IsTest => _options.UsesTestKeys;

    public async Task<PaymentLink> CreateLinkAsync(Guid reference, decimal total, string description, string returnUrl,
        DateTimeOffset expiresAt, CancellationToken ct)
    {
        var r = await SendAsync(HttpMethod.Post, "payment_links/", new JsonObject
        {
            ["amount"] = ToPaise(total), ["currency"] = "INR", ["accept_partial"] = false,
            ["reference_id"] = reference.ToString("N"), ["description"] = description,
            ["expire_by"] = expiresAt.ToUnixTimeSeconds(), ["reminder_enable"] = false,
            ["callback_url"] = returnUrl, ["callback_method"] = "get",
        }, ct);
        return Text(r, "id") is { } id && Text(r, "short_url") is { } url
            ? new PaymentLink(id, url) : throw new PaymentGatewayException("The payment provider sent an answer without a payment page.");
    }

    public async Task<PaymentLinkState> GetLinkAsync(string linkId, CancellationToken ct)
    {
        var r = await SendAsync(HttpMethod.Get, "payment_links/" + Uri.EscapeDataString(linkId), null, ct);
        var payment = r["payments"] is JsonArray { Count: > 0 } p ? p[0] as JsonObject : null;
        return new PaymentLinkState(Text(r, "status") ?? "", long.TryParse(Text(r, "amount_paid"), out var paid) ? paid : 0,
            Text(r, "currency") ?? "", Text(r, "reference_id"), payment is null ? null : Text(payment, "payment_id"));
    }

    public static long ToPaise(decimal rupees) => (long)Math.Round(rupees * 100, 0, MidpointRounding.AwayFromZero);

    /// <summary>X-Razorpay-Signature = hex HMAC-SHA256 of the raw body with the webhook secret.</summary>
    public static bool SignatureMatches(byte[] body, string? signature, string secret)
    {
        if (string.IsNullOrEmpty(signature) || secret.Length == 0) return false;
        var expected = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body)).ToLowerInvariant();
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(signature));
    }

    private static string? Text(JsonObject o, string key) => o[key]?.ToString();

    private async Task<JsonObject> SendAsync(HttpMethod method, string path, JsonObject? body, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
            using var res = await _http.SendAsync(req, ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
            {
                _log.LogWarning("Razorpay {Method} {Path} answered {Status}: {Body}", method, path, (int)res.StatusCode, text[..Math.Min(text.Length, 500)]);
                throw new PaymentGatewayException("The payment provider refused the request. Try again later.");
            }
            return JsonNode.Parse(text) as JsonObject ?? throw new PaymentGatewayException("The payment provider sent an unreadable answer.");
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            throw new PaymentGatewayException("The payment provider can't be reached. Try again in a moment.", e);
        }
    }
}

/// <summary>Development and tests without Razorpay keys: the "payment page" is the billing screen, and every payment succeeds.
/// The link id carries the reference and amount, so every API replica answers the same (compose and CI run two):
/// a table in one process's memory made a check that reached the other replica say "expired".</summary>
public sealed class SimulatedGateway : IPaymentGateway
{
    public string Name => "Simulated";
    public bool IsReady => true;
    public bool IsTest => true;

    public Task<PaymentLink> CreateLinkAsync(Guid reference, decimal total, string description, string returnUrl, DateTimeOffset expiresAt, CancellationToken ct) =>
        Task.FromResult(new PaymentLink($"sim_{reference:N}_{RazorpayGateway.ToPaise(total)}", returnUrl));

    // The id is only ever read back from our own payment row, and BillingService still checks amount and reference against it.
    public Task<PaymentLinkState> GetLinkAsync(string linkId, CancellationToken ct)
    {
        var parts = linkId.Split('_');
        return Task.FromResult(parts is ["sim", var reference, var paise] && long.TryParse(paise, out var amount)
            ? new PaymentLinkState("paid", amount, "INR", reference, "simpay_" + reference)
            : new PaymentLinkState("expired", 0, "INR", null, null)); // a link made by an older build
    }
}
