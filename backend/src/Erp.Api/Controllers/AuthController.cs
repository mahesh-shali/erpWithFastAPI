using System.Security.Claims;
using Erp.Api.Contracts;
using Erp.Api.Infrastructure;
using Erp.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Erp.Api.Controllers;

/// <summary>
/// Session-based login:
///  - login/register create a row in user_sessions and set an HttpOnly refresh cookie (path /api/auth);
///  - a short-lived access token (JWT with a "sid" claim) goes into an HttpOnly cookie for browsers, or into the body for
///    clients that send it in the Authorization header (desktop, scripts), see WebSession;
///  - the access token works only together with the HttpOnly binding cookie (path /) set at the same time;
///  - refresh rotates the cookie and issues a new access token (role re-read from the database);
///  - logout / session revocation makes every access token of that session invalid immediately.
/// </summary>
[ApiController]
[Route("api/auth")]
public class AuthController(IAuthService auth, ISessionService sessions, IOptions<LoginSessionOptions> options,
    IConfiguration cfg, ILoginThrottle throttle) : ControllerBase
{
    private readonly LoginSessionOptions _opt = options.Value;

    /// <summary>Self-service sign-up of a new organization. Off in production (Auth:AllowRegistration=false).</summary>
    [HttpPost("register"), AllowAnonymous, EnableRateLimiting("auth")]
    public async Task<ActionResult<AuthResponse>> Register(RegisterRequest req, CancellationToken ct)
    {
        if (!cfg.GetValue("Auth:AllowRegistration", true))
            return StatusCode(StatusCodes.Status403Forbidden, new ProblemDetails { Title = "Registration is disabled." });
        return Issue(await auth.RegisterAsync(req, Client(), ct));
    }

    [HttpPost("login"), AllowAnonymous, EnableRateLimiting("auth")]
    public async Task<ActionResult<AuthResponse>> Login(LoginRequest req, CancellationToken ct)
    {
        if (await throttle.IsLockedOutAsync(req.Email, ct))
        {
            Response.Headers.RetryAfter = ((int)throttle.Window.TotalSeconds).ToString();
            return StatusCode(StatusCodes.Status429TooManyRequests,
                new ProblemDetails { Title = "Too many failed sign-in attempts. Try again later." });
        }
        var res = await auth.LoginAsync(req, Client(), Request.Cookies[_opt.TrustedDeviceCookieName], ct);
        switch (res.Status)
        {
            case LoginStatus.TwoFactorRequired:
                // Password was right; no session yet. The client asks for the code and posts the login again with it.
                Response.Headers.CacheControl = "no-store";
                return Ok(new TwoFactorChallengeResponse());
            case LoginStatus.InvalidCredentials:
            case LoginStatus.InvalidTwoFactorCode:
                // Wrong codes count like wrong passwords, so the lockout also stops guessing codes.
                await throttle.RecordFailureAsync(req.Email, ct);
                return Unauthorized(new ProblemDetails
                {
                    Title = res.Status == LoginStatus.InvalidTwoFactorCode ? "Invalid verification code." : "Invalid email or password.",
                });
        }
        await throttle.ResetAsync(req.Email, ct);
        // "Remember this device": its own HttpOnly cookie, kept on sign-out, so the next sign-in here skips the code.
        if (res.TrustedDevice is { } trusted)
            Response.Cookies.Append(_opt.TrustedDeviceCookieName, trusted.Token, CookieOptions(trusted.ExpiresAt));
        return Issue(res.Auth!);
    }

    /// <summary>New access token from the refresh cookie. The cookie is rotated on every call.</summary>
    [HttpPost("refresh"), AllowAnonymous]
    public async Task<ActionResult<AuthResponse>> Refresh(CancellationToken ct)
    {
        var token = Request.Cookies[_opt.CookieName];
        var res = string.IsNullOrEmpty(token) ? null : await auth.RefreshAsync(token, Client(), ct);
        if (res is null)
        {
            ClearCookie();
            return Unauthorized(new ProblemDetails { Title = "Session expired. Please sign in again." });
        }
        return Issue(res);
    }

    /// <summary>Ends the current session (by access token if present, else by refresh cookie).</summary>
    [HttpPost("logout"), AllowAnonymous]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        await auth.LogoutAsync(CurrentSessionId(), Request.Cookies[_opt.CookieName], ct);
        ClearCookie();
        return NoContent();
    }

    [HttpGet("me"), Authorize]
    public ActionResult<UserDto> Me() => new UserDto(
        Guid.Parse(User.FindFirstValue("sub")!), User.FindFirstValue("email") ?? "",
        User.FindFirstValue("name") ?? "", User.FindFirstValue(AuthClaims.Role) ?? "",
        Guid.Parse(User.FindFirstValue(CustomClaims.OrgId)!));

    /// <summary>The caller's active sessions (devices).</summary>
    [HttpGet("sessions"), Authorize]
    public async Task<IReadOnlyList<SessionDto>> Sessions(CancellationToken ct)
    {
        var current = CurrentSessionId();
        return (await sessions.ListActiveAsync(UserId(), ct))
            .Select(s => new SessionDto(s.Id, s.CreatedAt, s.LastSeenAt, s.ExpiresAt, s.IpAddress, s.UserAgent, s.Id == current))
            .ToList();
    }

    /// <summary>Sign out one of the caller's own sessions (e.g. a lost device).</summary>
    [HttpDelete("sessions/{id:guid}"), Authorize]
    public async Task<IActionResult> RevokeSession(Guid id, CancellationToken ct)
        => await sessions.RevokeAsync(id, UserId(), "revoked_by_user", ct) ? NoContent() : NotFound();

    /// <summary>Sign out everywhere except this session.</summary>
    [HttpPost("logout-others"), Authorize]
    public async Task<ActionResult<object>> LogoutOthers(CancellationToken ct)
        => Ok(new { revoked = await sessions.RevokeAllForUserAsync(UserId(), "logout_others", ct, CurrentSessionId()) });

    // ---------- helpers ----------
    private ActionResult<AuthResponse> Issue(AuthResult r)
    {
        Response.Cookies.Append(_opt.CookieName, r.RefreshToken, CookieOptions(r.SessionExpiresAt));
        if (r.Binding is not null)
            Response.Cookies.Append(TokenBinding.CookieName, r.Binding, CookieOptions(r.SessionExpiresAt, path: "/"));
        Response.Headers.CacheControl = "no-store";
        if (!WebSession.IsBrowser(Request)) return Ok(r.Response);
        Response.Cookies.Append(WebSession.CookieName, r.Response.AccessToken!, CookieOptions(r.SessionExpiresAt, path: "/"));
        return Ok(r.Response with { AccessToken = null });
    }

    private void ClearCookie()
    {
        Response.Cookies.Delete(_opt.CookieName, CookieOptions(null));
        Response.Cookies.Delete(TokenBinding.CookieName, CookieOptions(null, path: "/"));
        Response.Cookies.Delete(WebSession.CookieName, CookieOptions(null, path: "/"));
    }

    private CookieOptions CookieOptions(DateTime? expires, string path = "/api/auth") => new()
    {
        HttpOnly = true,                 // not readable by JavaScript (XSS can't steal it)
        Secure = Request.IsHttps,        // HTTPS in production (X-Forwarded-Proto from the proxy)
        SameSite = SameSiteMode.Strict,  // not sent on cross-site requests (CSRF)
        Path = path,                     // default: only sent to the auth endpoints
        Expires = expires,
        IsEssential = true,
    };

    private ClientInfo Client() => new(HttpContext.Connection.RemoteIpAddress?.ToString(), Request.Headers.UserAgent.ToString());

    private Guid UserId() => Guid.Parse(User.FindFirstValue("sub")!);

    private Guid? CurrentSessionId() =>
        Guid.TryParse(User.FindFirstValue(AuthClaims.SessionId), out var id) ? id : null;
}
