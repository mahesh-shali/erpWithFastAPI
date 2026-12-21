using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Erp.Api.Services;

/// <summary>GST Suvidha Provider (ClearTax): GSP_BASE_URL is the API address of its sandbox or of production.</summary>
public sealed class GspOptions
{
    public string BaseUrl { get; set; } = "";
    /// <summary>Documents made there have no legal value. Default: the address says "sandbox" or "staging".</summary>
    public bool IsSandbox { get; set; }

    public static GspOptions FromConfiguration(IConfiguration cfg)
    {
        var o = new GspOptions { BaseUrl = (cfg["GSP_BASE_URL"] ?? "").Trim().TrimEnd('/') };
        if (o.BaseUrl.Length > 0 && (!Uri.TryCreate(o.BaseUrl, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException("GSP_BASE_URL must be an https:// address (it carries access tokens).");
        o.IsSandbox = bool.TryParse(cfg["GSP_SANDBOX"], out var s) ? s
            : o.BaseUrl.Contains("sandbox", StringComparison.OrdinalIgnoreCase) || o.BaseUrl.Contains("staging", StringComparison.OrdinalIgnoreCase);
        return o;
    }
}

/// <param name="Token">The organization's own access token.</param>
public sealed record GspCaller(string Token, string Gstin);

/// <param name="RegisteredAt">UTC.</param>
public sealed record GspResult(string Number, string? AckNo, DateTime? RegisteredAt, DateTime? ValidUntil, string? SignedQr);

/// <summary>The provider or the government portal refused it: nothing was registered by this call.</summary>
/// <param name="existing">A refusal as a duplicate that names the document already registered (the portal's DUPIRN details).</param>
public sealed class GspRejectedException(string message, GspResult? existing = null) : Exception(message)
{
    public GspResult? Existing { get; } = existing;
}

/// <summary>No clear answer (timeout, server error): it may have been registered.</summary>
public sealed class GspUnknownException(string message, Exception? inner = null) : Exception(message, inner);

public interface IGspClient
{
    bool IsConfigured { get; }
    bool IsTest { get; }
    bool IsSimulated { get; }
    Task<GspResult> GenerateIrnAsync(GspCaller caller, JsonObject invoice);
    /// <param name="byIrn">The bill belongs to an e-invoice (the body carries its Irn) or stands on its own.</param>
    Task<GspResult> GenerateEWayBillAsync(GspCaller caller, JsonObject bill, bool byIrn);
    /// <param name="reason">1 duplicate, 2 data entry mistake, 3 order cancelled, 4 others.</param>
    Task CancelIrnAsync(GspCaller caller, string irn, int reason, string remarks);
    Task CancelEWayBillAsync(GspCaller caller, string number, int reason, string remarks);
}

/// <summary>
/// ClearTax's e-invoicing API (docs.cleartax.in, "ClearTax e-Invoicing APIs"). HTTP 200 also carries refusals, in ErrorDetails.
/// Calls take no cancellation token on purpose: a closed browser tab must not lose the answer of a registration.
/// </summary>
public sealed class ClearTaxClient(HttpClient http, GspOptions options, ILogger<ClearTaxClient> log) : IGspClient
{
    private static readonly string[] EwbReasons = ["DUPLICATE", "DATA_ENTRY_MISTAKE", "ORDER_CANCELLED", "OTHERS"];

    public bool IsConfigured => options.BaseUrl.Length > 0;
    public bool IsTest => options.IsSandbox;
    public bool IsSimulated => false;

    public async Task<GspResult> GenerateIrnAsync(GspCaller caller, JsonObject invoice) =>
        Read(First(await SendAsync(HttpMethod.Put, "/einv/v2/eInvoice/generate", caller,
            new JsonArray(new JsonObject { ["transaction"] = invoice.DeepClone() }))), "Irn");

    public async Task<GspResult> GenerateEWayBillAsync(GspCaller caller, JsonObject bill, bool byIrn) =>
        Read(First(byIrn
            ? await SendAsync(HttpMethod.Post, "/einv/v2/eInvoice/ewaybill", caller, new JsonArray(bill.DeepClone()))
            : await SendAsync(HttpMethod.Put, "/einv/v3/ewaybill/generate", caller, bill)), "EwbNo");

    public async Task CancelIrnAsync(GspCaller caller, string irn, int reason, string remarks)
    {
        var r = First(await SendAsync(HttpMethod.Put, "/einv/v2/eInvoice/cancel", caller, new JsonArray(
            new JsonObject { ["irn"] = irn, ["CnlRsn"] = reason.ToString(CultureInfo.InvariantCulture), ["CnlRem"] = remarks })));
        if (Text(r["document_status"]) != "IRN_CANCELLED") throw Refusal(r);
    }

    public async Task CancelEWayBillAsync(GspCaller caller, string number, int reason, string remarks)
    {
        var r = First(await SendAsync(HttpMethod.Post, "/einv/v2/eInvoice/ewaybill/cancel", caller, new JsonObject
        {
            ["ewbNo"] = long.Parse(number, CultureInfo.InvariantCulture), ["cancelRsnCode"] = EwbReasons[reason - 1], ["cancelRmrk"] = remarks,
        }));
        if (Text(r["ewbStatus"]) != "CANCELLED") throw Refusal(r);
    }

    private static GspResult Read(JsonObject r, string numberKey)
    {
        if (r["govt_response"] is not JsonObject g || Text(g[numberKey]) is not { Length: > 0 } number || Text(g["Success"]) == "N")
            throw Refusal(r, numberKey == "Irn" ? DuplicateIrn(r) : null);
        return numberKey == "Irn"
            ? new GspResult(number, Text(g["AckNo"]), FromIndia(Text(g["AckDt"])), null, Text(g["SignedQRCode"]))
            : new GspResult(number, null, FromIndia(Text(g["EwbDt"])), FromIndia(Text(g["EwbValidTill"])), null);
    }

    /// <summary>
    /// "Duplicate IRN" comes with the IRN already registered for the invoice number in InfoDtls (InfCd DUPIRN, Desc = { AckNo,
    /// AckDt, Irn }, Desc sometimes as JSON text). The signed QR isn't in it.
    /// </summary>
    private static GspResult? DuplicateIrn(JsonObject r)
    {
        if ((r["govt_response"] as JsonObject)?["InfoDtls"] is not JsonArray infos) return null;
        foreach (var info in infos.OfType<JsonObject>())
        {
            if (Text(info["InfCd"]) != "DUPIRN") continue;
            var desc = info["Desc"] as JsonObject;
            if (desc is null && Text(info["Desc"]) is { } text)
            {
                try { desc = JsonNode.Parse(text) as JsonObject; } catch (JsonException) { }
            }
            if (desc is not null && Text(desc["Irn"]) is { Length: 64 } irn)
                return new GspResult(irn, Text(desc["AckNo"]), FromIndia(Text(desc["AckDt"])), null, null);
        }
        return null;
    }

    /// <summary>What the answer says is wrong; an answer that names no error leaves the outcome open.</summary>
    private static Exception Refusal(JsonObject r, GspResult? existing = null)
    {
        var details = (r["govt_response"] as JsonObject)?["ErrorDetails"] ?? r["errorDetails"] ?? r["error_response"] ?? r["errors"];
        IEnumerable<JsonNode?> list = details is JsonArray a ? a : new[] { details }; // not [details]: that would build a JsonArray and re-parent the node
        var messages = list.OfType<JsonObject>().Select(e => Text(e["error_message"])).Where(m => !string.IsNullOrWhiteSpace(m)).Distinct().ToList();
        return messages.Count == 0
            ? new GspUnknownException("The GST provider's answer can't be read.")
            : new GspRejectedException(string.Join(" · ", messages), existing);
    }

    /// <summary>"2023-04-11 13:38:00", India time, as UTC.</summary>
    private static DateTime? FromIndia(string? s) =>
        DateTime.TryParseExact(s, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? DateTime.SpecifyKind(d.AddMinutes(-330), DateTimeKind.Utc) : null;

    private static string? Text(JsonNode? n) => n?.ToString();

    private static JsonObject First(JsonNode? n) =>
        (n is JsonArray a ? a.FirstOrDefault() : n) as JsonObject ?? throw new GspUnknownException("The GST provider's answer can't be read.");

    private async Task<JsonNode?> SendAsync(HttpMethod method, string path, GspCaller caller, JsonNode body)
    {
        using var req = new HttpRequestMessage(method, options.BaseUrl + path) { Content = JsonContent.Create(body) };
        req.Headers.TryAddWithoutValidation("X-Cleartax-Auth-Token", caller.Token);
        req.Headers.TryAddWithoutValidation("gstin", caller.Gstin);
        try
        {
            using var res = await http.SendAsync(req);
            if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new GspRejectedException("The GST provider refused the access token or the GSTIN. Check Settings › Plan & billing.");
            var text = await res.Content.ReadAsStringAsync();
            if ((int)res.StatusCode is >= 400 and < 500 and not 408 and not 429)
            {
                log.LogWarning("GSP {Path} answered {Status}: {Body}", path, (int)res.StatusCode, text[..Math.Min(text.Length, 500)]);
                throw new GspRejectedException($"The GST provider refused the request ({(int)res.StatusCode}).");
            }
            if (!res.IsSuccessStatusCode) throw new GspUnknownException($"The GST provider has a problem ({(int)res.StatusCode}).");
            return JsonNode.Parse(text);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            throw new GspUnknownException("The GST provider did not answer.", e);
        }
    }
}

/// <summary>Development and tests without GSP_BASE_URL: made-up numbers, marked as test documents everywhere.</summary>
public sealed class SimulatedGsp(TimeProvider clock) : IGspClient
{
    public bool IsConfigured => true;
    public bool IsTest => true;
    public bool IsSimulated => true;
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public Task<GspResult> GenerateIrnAsync(GspCaller caller, JsonObject invoice)
    {
        var irn = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        return Task.FromResult(new GspResult(irn, Digits(15), Now, null, $"TEST ONLY, NOT A VALID E-INVOICE {irn}"));
    }

    public Task<GspResult> GenerateEWayBillAsync(GspCaller caller, JsonObject bill, bool byIrn) =>
        Task.FromResult(new GspResult(Digits(12), null, Now, Now.AddDays(1), null));

    public Task CancelIrnAsync(GspCaller caller, string irn, int reason, string remarks) => Task.CompletedTask;
    public Task CancelEWayBillAsync(GspCaller caller, string number, int reason, string remarks) => Task.CompletedTask;

    private static string Digits(int n)
    {
        var sb = new StringBuilder("9");
        while (sb.Length < n) sb.Append(RandomNumberGenerator.GetInt32(10));
        return sb.ToString();
    }
}

/// <summary>
/// Encrypts the organizations' GSP tokens at rest (AES-256-GCM; the organization id is authenticated with it, so a row copied
/// to another organization doesn't decrypt). The key comes from JWT_SECRET: after changing that, tokens are entered again.
/// </summary>
public sealed class GspTokenProtector(string secret)
{
    private readonly byte[] _key = HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret), 32, info: "erp gsp token v1"u8.ToArray());

    public string Protect(string token, Guid organizationId)
    {
        var plain = Encoding.UTF8.GetBytes(token);
        var data = new byte[12 + 16 + plain.Length]; // nonce, tag, ciphertext
        RandomNumberGenerator.Fill(data.AsSpan(0, 12));
        using var aes = new AesGcm(_key, 16);
        aes.Encrypt(data.AsSpan(0, 12), plain, data.AsSpan(28), data.AsSpan(12, 16), organizationId.ToByteArray());
        return Convert.ToBase64String(data);
    }

    /// <summary>Null when it can't be decrypted (the secret was changed, or the stored value is damaged).</summary>
    public string? Unprotect(string value, Guid organizationId)
    {
        try
        {
            var data = Convert.FromBase64String(value);
            if (data.Length < 28) return null; // shorter than nonce + tag
            var plain = new byte[data.Length - 28];
            using var aes = new AesGcm(_key, 16);
            aes.Decrypt(data.AsSpan(0, 12), data.AsSpan(28), data.AsSpan(12, 16), plain, organizationId.ToByteArray());
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception e) when (e is CryptographicException or FormatException) { return null; }
    }
}
