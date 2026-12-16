using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Erp.Api.IntegrationTests;

/// <summary>An access token works only in the browser that signed in: copied elsewhere it is refused.</summary>
[Collection(ApiCollection.Name)]
public class TokenBindingTests(ApiFactory factory)
{
    private const string BindingCookie = "erp_bind";
    private const string AdminOnly = "/api/users";

    private static void UseToken(HttpClient c, string? token) =>
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

    /// <summary>One "browser": its own cookie jar (or none), signed in.</summary>
    private async Task<(HttpClient Browser, AuthResponse Auth, HttpResponseMessage Login)> SignIn(
        string email, string password, bool cookies = true, string? userAgent = null)
    {
        var c = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = cookies });
        if (userAgent is not null) c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", userAgent);
        var res = await c.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password));
        res.EnsureSuccessStatusCode();
        var auth = (await res.Content.ReadFromJsonAsync<AuthResponse>())!;
        UseToken(c, auth.AccessToken);
        return (c, auth, res);
    }

    private static string[] SetCookies(HttpResponseMessage res) =>
        res.Headers.TryGetValues("Set-Cookie", out var v) ? v.ToArray() : [];

    [Fact]
    public async Task A_super_admins_token_pasted_into_another_users_browser_is_refused()
    {
        var (admin, adminAuth, _) = await SignIn("admin@demo.com", "Admin@123");
        var (staff, staffAuth, _) = await SignIn("staff@demo.com", "Staff@1234");
        (await admin.GetAsync(AdminOnly)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await staff.GetAsync(AdminOnly)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        UseToken(staff, adminAuth.AccessToken); // the attack: swap the token in the browser's storage

        (await staff.GetAsync(AdminOnly)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await staff.GetAsync("/api/auth/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // What the web app does on a 401: refresh. That gives the browser its own user back, never the admin.
        var refreshed = await staff.PostAsync("/api/auth/refresh", null);
        var own = (await refreshed.Content.ReadFromJsonAsync<AuthResponse>())!;
        own.User.Id.Should().Be(staffAuth.User.Id);
        UseToken(staff, own.AccessToken);
        (await staff.GetAsync("/api/auth/me")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await staff.GetAsync(AdminOnly)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // The admin, whose token was copied, is not disturbed.
        (await admin.GetAsync(AdminOnly)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_copied_token_without_any_cookie_is_refused()
    {
        var (_, auth, _) = await SignIn("admin@demo.com", "Admin@123");
        var tool = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false }); // curl, Postman
        UseToken(tool, auth.AccessToken);

        (await tool.GetAsync(AdminOnly)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Tokens_issued_before_and_after_a_refresh_both_work_in_their_own_browser()
    {
        var (browser, first, _) = await SignIn("admin@demo.com", "Admin@123");
        var second = (await (await browser.PostAsync("/api/auth/refresh", null)).Content.ReadFromJsonAsync<AuthResponse>())!;

        foreach (var token in new[] { first.AccessToken, second.AccessToken }) // e.g. two tabs, one not refreshed yet
        {
            UseToken(browser, token);
            (await browser.GetAsync(AdminOnly)).StatusCode.Should().Be(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task The_binding_cookie_is_httponly_sent_to_every_path_and_deleted_on_sign_out()
    {
        var (browser, _, login) = await SignIn("admin@demo.com", "Admin@123");
        var cookie = SetCookies(login).Should().ContainSingle(c => c.StartsWith(BindingCookie + "=")).Subject;
        cookie.Should().Contain("httponly").And.Contain("samesite=strict").And.Contain("path=/;");
        var value = cookie.Split(';')[0][(BindingCookie.Length + 1)..];
        (await login.Content.ReadAsStringAsync()).Should().NotContain(value); // JavaScript never sees it

        var logout = await browser.PostAsync("/api/auth/logout", null);
        SetCookies(logout).Should().Contain(c => c.StartsWith(BindingCookie + "=;") && c.Contains("1970"));
    }

    [Theory]
    [InlineData("ERP-Desktop/1.6.0 (win32) Electron/33.2.0", false)] // ignores the cookie: would be locked out
    [InlineData("ERP-Desktop/1.7.0 (win32) Electron/33.2.0", true)]
    [InlineData("ERP-Desktop/nonsense", true)]
    [InlineData("Mozilla/5.0 ERP-Desktop/1.6.0", true)]
    public async Task Only_desktop_versions_that_cannot_send_the_cookie_get_an_unbound_token(string userAgent, bool bound)
    {
        var (client, _, login) = await SignIn("admin@demo.com", "Admin@123", cookies: false, userAgent);

        SetCookies(login).Any(c => c.StartsWith(BindingCookie + "=")).Should().Be(bound);
        (await client.GetAsync(AdminOnly)).StatusCode.Should().Be(bound ? HttpStatusCode.Unauthorized : HttpStatusCode.OK);
    }
}
