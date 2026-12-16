using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;

namespace Erp.Api.Infrastructure;

/// <summary>
/// Ties an access token to the browser that signed in. At sign-in the browser gets an HttpOnly cookie with a secret
/// value that page scripts can't read, and the token carries that
/// value's fingerprint in its signed "bnd" claim. A token that arrives without its own cookie was copied from
/// somewhere else and is refused, here and in the AI service (ai-service/app/auth.py: keep both in step).
/// </summary>
public static partial class TokenBinding
{
    public const string CookieName = "erp_bind";
    /// <summary>How the API hands the value to the AI service (HTTP header / gRPC metadata key).</summary>
    public const string ForwardHeader = "x-token-binding";

    /// <summary>First desktop version that stores the cookie and sends it back.</summary>
    private static readonly Version FirstBindingDesktop = new(1, 7, 0);

    /// <summary>
    /// The session's secret value. Derived, not stored: every refresh gives the same value, so tabs holding an older
    /// token of the session keep working, and the database holds nothing worth stealing.
    /// </summary>
    public static string ValueFor(Guid sessionId, string jwtSecret) => WebEncoders.Base64UrlEncode(
        HMACSHA256.HashData(Encoding.UTF8.GetBytes(jwtSecret), Encoding.UTF8.GetBytes($"token-binding:{sessionId:D}")));

    /// <summary>What goes into the token. A token is readable by its holder, so it must not contain the value itself.</summary>
    public static string Fingerprint(string value) =>
        WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <param name="claim">The token's "bnd" claim; null = issued unbound (see <see cref="CanBind"/>), which can't be
    /// faked because removing the claim breaks the signature.</param>
    public static bool Matches(string? claim, string? presented) =>
        claim is null || (!string.IsNullOrEmpty(presented) && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(claim), Encoding.UTF8.GetBytes(Fingerprint(presented))));

    /// <summary>
    /// False only for installed desktop apps older than the one that knows the cookie: they would be locked out.
    /// Lying about the user agent only weakens the liar's own token.
    /// </summary>
    public static bool CanBind(string? userAgent)
    {
        var m = DesktopUserAgent().Match(userAgent ?? "");
        return !m.Success || !Version.TryParse(m.Groups[1].Value, out var v) || v >= FirstBindingDesktop;
    }

    [GeneratedRegex(@"^ERP-Desktop/(\d{1,5}\.\d{1,5}\.\d{1,5})\b")]
    private static partial Regex DesktopUserAgent();
}
