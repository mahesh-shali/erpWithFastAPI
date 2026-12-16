using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>Master › Active Sessions: an administrator ends other people's sessions.</summary>
[Collection(ApiCollection.Name)]
public class SessionAdminTests(ApiFactory factory)
{
    private const string Pw = "Passw0rd!";

    private async Task<(HttpClient Client, AuthResponse Auth)> Start(string url, object body)
    {
        var c = factory.CreateClient();
        var res = await c.PostAsJsonAsync(url, body);
        res.EnsureSuccessStatusCode();
        var auth = (await res.Content.ReadFromJsonAsync<AuthResponse>())!;
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return (c, auth);
    }

    private Task<(HttpClient Client, AuthResponse Auth)> NewOrg() => Start("/api/auth/register",
        new RegisterRequest("Sess " + Guid.NewGuid().ToString("N")[..6], $"owner{Guid.NewGuid():N}@x.com", Pw, "Owner"));

    private Task<(HttpClient Client, AuthResponse Auth)> SignIn(string email) => Start("/api/auth/login", new LoginRequest(email, Pw));

    private async Task<(HttpClient Client, AuthResponse Auth)> NewUser(HttpClient owner, string role)
    {
        var email = $"{role.ToLowerInvariant()}{Guid.NewGuid():N}@x.com";
        (await owner.PostAsJsonAsync("/api/users", new CreateUserRequest(email, $"The {role}", Pw, role))).EnsureSuccessStatusCode();
        return await SignIn(email);
    }

    private static async Task<HttpStatusCode> Me(HttpClient c) => (await c.GetAsync("/api/auth/me")).StatusCode;
    private static Task<PagedResult<OrgSessionDto>?> List(HttpClient c, string query = "") =>
        c.GetFromJsonAsync<PagedResult<OrgSessionDto>>("/api/sessions" + query);

    [Fact]
    public async Task Owner_sees_everyones_sessions_and_ends_one_at_once()
    {
        var (owner, ownerAuth) = await NewOrg();
        var (staff, staffAuth) = await NewUser(owner, "User");
        var (laptop, _) = await SignIn(staffAuth.User.Email);
        (await Me(staff)).Should().Be(HttpStatusCode.OK); // now cached as active

        var list = (await List(owner))!;
        list.Total.Should().Be(3);
        list.Items.Single(s => s.Current).Should().Match<OrgSessionDto>(s => s.Id == ownerAuth.SessionId && !s.CanRevoke);
        list.Items.Single(s => s.Id == staffAuth.SessionId).CanRevoke.Should().BeTrue();

        (await owner.DeleteAsync($"/api/sessions/{staffAuth.SessionId}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await Me(staff)).Should().Be(HttpStatusCode.Unauthorized);
        (await staff.PostAsync("/api/auth/refresh", null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized); // can't renew it
        (await Me(laptop)).Should().Be(HttpStatusCode.OK);
        (await List(owner, "?search=THE user"))!.Items.Should().ContainSingle();
        (await owner.DeleteAsync($"/api/sessions/{staffAuth.SessionId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.DeleteAsync($"/api/sessions/{ownerAuth.SessionId}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_user_or_everyone_can_be_signed_out_everywhere()
    {
        var (owner, ownerAuth) = await NewOrg();
        var (staff, staffAuth) = await NewUser(owner, "User");
        var (laptop, _) = await SignIn(staffAuth.User.Email);
        var (manager, _) = await NewUser(owner, "Manager");

        var res = await owner.PostAsync($"/api/sessions/revoke-user/{staffAuth.User.Id}", null);
        (await res.Content.ReadFromJsonAsync<RevokedSessionsDto>())!.Revoked.Should().Be(2);
        (await Me(staff)).Should().Be(HttpStatusCode.Unauthorized);
        (await Me(laptop)).Should().Be(HttpStatusCode.Unauthorized);
        (await Me(manager)).Should().Be(HttpStatusCode.OK);

        var (ownersPhone, _) = await SignIn(ownerAuth.User.Email);
        res = await owner.PostAsync("/api/sessions/revoke-everyone", null);
        (await res.Content.ReadFromJsonAsync<RevokedSessionsDto>())!.Revoked.Should().Be(2);
        (await Me(manager)).Should().Be(HttpStatusCode.Unauthorized);
        (await Me(ownersPhone)).Should().Be(HttpStatusCode.Unauthorized);
        (await Me(owner)).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_hierarchy_and_page_right_decide_who_may_end_sessions()
    {
        var (owner, ownerAuth) = await NewOrg();
        var (admin, _) = await NewUser(owner, "Admin");
        var (otherAdmin, otherAdminAuth) = await NewUser(owner, "Admin");
        var (manager, managerAuth) = await NewUser(owner, "Manager");

        (await manager.GetAsync("/api/sessions")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await manager.PostAsync("/api/sessions/revoke-everyone", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await List(admin))!.Items.Single(s => s.Id == ownerAuth.SessionId).CanRevoke.Should().BeFalse();
        (await admin.DeleteAsync($"/api/sessions/{ownerAuth.SessionId}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await admin.PostAsync($"/api/sessions/revoke-user/{otherAdminAuth.User.Id}", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await admin.DeleteAsync($"/api/sessions/{managerAuth.SessionId}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        await admin.PostAsync("/api/sessions/revoke-everyone", null); // only everyone below an Admin
        (await Me(owner)).Should().Be(HttpStatusCode.OK);
        (await Me(otherAdmin)).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Another_organizations_sessions_are_invisible_and_untouchable()
    {
        var (owner, _) = await NewOrg();
        var (stranger, strangerAuth) = await NewOrg();

        (await List(owner))!.Items.Should().OnlyContain(s => s.Id != strangerAuth.SessionId);
        (await owner.DeleteAsync($"/api/sessions/{strangerAuth.SessionId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.PostAsync($"/api/sessions/revoke-user/{strangerAuth.User.Id}", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await owner.PostAsync("/api/sessions/revoke-everyone", null);
        (await Me(stranger)).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_open_live_stream_ends_when_its_session_is_revoked()
    {
        var (owner, _) = await NewOrg();
        var (staff, staffAuth) = await NewUser(owner, "User");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40)); // a ping comes every 20 s
        using var stream = await staff.GetAsync("/api/chat/stream", HttpCompletionOption.ResponseHeadersRead, cts.Token);
        using var reader = new StreamReader(await stream.Content.ReadAsStreamAsync(cts.Token));

        (await owner.DeleteAsync($"/api/sessions/{staffAuth.SessionId}")).EnsureSuccessStatusCode();

        var act = async () => { while (await reader.ReadLineAsync(cts.Token) is not null) { } };
        await act.Should().NotThrowAsync(); // reaches the end instead of running into the timeout
    }
}
