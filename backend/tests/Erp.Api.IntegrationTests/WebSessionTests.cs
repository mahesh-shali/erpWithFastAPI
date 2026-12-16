using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>The web app signs in with an HttpOnly session cookie and never sees a token.</summary>
[Collection(ApiCollection.Name)]
public class WebSessionTests(ApiFactory factory)
{
    private const string SessionCookie = "erp_session=";

    private HttpClient WebApp()
    {
        var c = factory.CreateClient();
        c.DefaultRequestHeaders.Add("X-ERP-Client", "web");
        return c;
    }

    private static Task<HttpResponseMessage> SignIn(HttpClient c, string email = "admin@demo.com", string password = "Admin@123") =>
        c.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password));

    private static string Cookie(HttpResponseMessage res, string name) =>
        res.Headers.GetValues("Set-Cookie").Single(v => v.StartsWith(name));

    [Fact]
    public async Task Sign_in_puts_the_token_in_an_httponly_cookie_and_not_in_the_body()
    {
        var c = WebApp();
        var login = await SignIn(c);

        login.StatusCode.Should().Be(HttpStatusCode.OK);
        (await login.Content.ReadAsStringAsync()).Should().NotContain("accessToken").And.NotContain("eyJ").And.Contain("admin@demo.com");
        Cookie(login, SessionCookie).Should().Contain("httponly").And.Contain("samesite=strict").And.Contain("path=/;");

        (await c.GetAsync("/api/users")).StatusCode.Should().Be(HttpStatusCode.OK); // no Authorization header
        var refresh = await c.PostAsync("/api/auth/refresh", null);
        (await refresh.Content.ReadAsStringAsync()).Should().NotContain("accessToken");
        (await c.GetAsync("/api/users")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_script_in_the_page_cannot_get_a_token_by_leaving_out_our_header()
    {
        var c = WebApp();
        await SignIn(c);
        c.DefaultRequestHeaders.Remove("X-ERP-Client");
        c.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-origin"); // added by the browser itself, scripts can't remove it

        var refresh = await c.PostAsync("/api/auth/refresh", null);

        refresh.StatusCode.Should().Be(HttpStatusCode.OK);
        (await refresh.Content.ReadAsStringAsync()).Should().NotContain("accessToken");
    }

    [Fact]
    public async Task Changing_data_with_the_cookie_needs_the_web_apps_header()
    {
        var c = WebApp();
        await SignIn(c);
        var category = new { name = "Cat " + Guid.NewGuid().ToString("N")[..8], description = (string?)null, isActive = true };

        c.DefaultRequestHeaders.Remove("X-ERP-Client"); // what a form on another site would send
        (await c.PostAsJsonAsync("/api/item-categories", category)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await c.GetAsync("/api/auth/me")).StatusCode.Should().Be(HttpStatusCode.OK);

        c.DefaultRequestHeaders.Add("X-ERP-Client", "web");
        (await c.PostAsJsonAsync("/api/item-categories", category)).StatusCode.Should().NotBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Sign_out_ends_the_session_and_deletes_the_cookie()
    {
        var c = WebApp();
        var login = await SignIn(c);
        var cookies = string.Join("; ", login.Headers.GetValues("Set-Cookie").Select(v => v.Split(';')[0]));

        var logout = await c.PostAsync("/api/auth/logout", null);

        logout.StatusCode.Should().Be(HttpStatusCode.NoContent);
        Cookie(logout, SessionCookie).Should().StartWith("erp_session=;");
        (await c.GetAsync("/api/auth/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        // Even all cookies, copied before signing out, are worthless now.
        var copy = factory.CreateClient(new() { HandleCookies = false });
        copy.DefaultRequestHeaders.Add("Cookie", cookies);
        (await copy.GetAsync("/api/auth/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_super_admins_session_cookie_pasted_into_another_users_browser_is_refused()
    {
        var stolen = Cookie(await SignIn(WebApp()), SessionCookie).Split(';')[0];
        var staffLogin = await SignIn(WebApp(), "staff@demo.com", "Staff@1234");
        var staffBinding = Cookie(staffLogin, "erp_bind=").Split(';')[0];

        var c = factory.CreateClient(new() { HandleCookies = false });
        c.DefaultRequestHeaders.Add("Cookie", $"{stolen}; {staffBinding}");

        (await c.GetAsync("/api/users")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Clients_that_send_the_header_themselves_still_get_the_token_in_the_body()
    {
        var c = factory.CreateClient(); // desktop main process, k6, scripts
        var login = await SignIn(c);

        var auth = (await login.Content.ReadFromJsonAsync<AuthResponse>())!;
        login.Headers.GetValues("Set-Cookie").Should().NotContain(v => v.StartsWith(SessionCookie));
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        (await c.GetAsync("/api/users")).StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
