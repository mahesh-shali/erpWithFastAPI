namespace Erp.Api.Infrastructure;

/// <summary>
/// The web app never holds a token: for browsers the access token travels in the HttpOnly cookie
/// <see cref="CookieName"/> instead of the response body and the Authorization header. Other clients (desktop main
/// process, load tests, scripts) keep using the body and the header.
/// </summary>
public static class WebSession
{
    public const string CookieName = "erp_session";
    /// <summary>Sent by the web app on every request, see <see cref="TokenFrom"/>.</summary>
    public const string ClientHeader = "X-ERP-Client";
    public const string WebClient = "web";

    /// <summary>
    /// Browsers also add Sec-Fetch-Site themselves and scripts can't remove it, so a script injected into the page
    /// can't get a token into its hands by leaving our header out.
    /// </summary>
    public static bool IsBrowser(HttpRequest req) => HasClientHeader(req) || req.Headers.ContainsKey("Sec-Fetch-Site");

    /// <summary>
    /// The token of a cookie-authenticated request. Cookies are sent by the browser on its own, so anything that can
    /// change data must also carry our header: another site can't add it (CSRF; on top of SameSite=Strict).
    /// An Authorization header, when present, wins.
    /// </summary>
    public static string? TokenFrom(HttpRequest req) =>
        req.Headers.ContainsKey("Authorization") || !(IsReadOnly(req.Method) || HasClientHeader(req))
            ? null
            : req.Cookies[CookieName];

    private static bool HasClientHeader(HttpRequest req) => req.Headers[ClientHeader] == WebClient;
    private static bool IsReadOnly(string method) =>
        HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);
}
