using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>Machine Register, Rejection Reasons, Terms &amp; Conditions and the normalized states (ROADMAP.md Phase 3).</summary>
[Collection(ApiCollection.Name)]
public class GeneralMasterTests(ApiFactory factory)
{
    private const string Pw = "Passw0rd!";

    private async Task<HttpClient> NewOrg()
    {
        var c = factory.CreateClient();
        var res = await c.PostAsJsonAsync("/api/auth/register",
            new RegisterRequest("Org " + Guid.NewGuid().ToString("N")[..6], $"owner{Guid.NewGuid():N}@x.com", Pw, "Owner"));
        res.EnsureSuccessStatusCode();
        var auth = (await res.Content.ReadFromJsonAsync<AuthResponse>())!;
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return c;
    }

    private async Task<HttpClient> NewUserIn(HttpClient owner, string role)
    {
        var email = $"{role.ToLowerInvariant()}{Guid.NewGuid():N}@x.com";
        (await owner.PostAsJsonAsync("/api/users", new CreateUserRequest(email, role, Pw, role))).EnsureSuccessStatusCode();
        var c = factory.CreateClient();
        var auth = (await (await c.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, Pw))).Content.ReadFromJsonAsync<AuthResponse>())!;
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return c;
    }

    private static async Task<T> Ok<T>(HttpResponseMessage res)
    {
        if (!res.IsSuccessStatusCode) throw new Exception($"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        return (await res.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task<string> Error(HttpResponseMessage res, HttpStatusCode expected)
    {
        var text = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(expected, text);
        return text;
    }

    [Fact]
    public async Task Machines_name_their_process_and_protect_it()
    {
        var c = await NewOrg();
        var turn = await Ok<ProcessDto>(await c.PostAsJsonAsync("/api/processes", new UpsertProcessRequest("TURN", "CNC turning", "In-house", 600m, null)));
        var req = new UpsertMachineRequest(" cnc-01 ", "CNC lathe", turn.Id, "Ace", "LT-2", "SN 42", "Bay 1", "250 x 500 mm", new DateOnly(2022, 4, 1), " ");
        var m = await Ok<MachineDto>(await c.PostAsJsonAsync("/api/machines", req));
        m.Should().BeEquivalentTo(new { Code = "CNC-01", Process = "TURN", Make = "Ace", InstalledOn = new DateOnly(2022, 4, 1), Remarks = (string?)null, IsActive = true });
        (await Error(await c.PostAsJsonAsync("/api/machines", req), HttpStatusCode.Conflict)).Should().Contain("already exists");
        (await Error(await c.PostAsJsonAsync("/api/machines", new UpsertMachineRequest("X", "X", Guid.NewGuid())), HttpStatusCode.NotFound)).Should().Contain("Process");

        // Its process can't be deleted; made inactive, the machine keeps it but a new machine can't take it.
        (await Error(await c.DeleteAsync($"/api/processes/{turn.Id}"), HttpStatusCode.Conflict)).Should().Contain("1 machine(s)");
        await Ok<ProcessDto>(await c.PutAsJsonAsync($"/api/processes/{turn.Id}", new UpsertProcessRequest("TURN", "CNC turning", "In-house", 600m, null, false)));
        (await Ok<MachineDto>(await c.PutAsJsonAsync($"/api/machines/{m.Id}", req with { Name = "Lathe", IsActive = false }))).Name.Should().Be("Lathe");
        (await Error(await c.PostAsJsonAsync("/api/machines", new UpsertMachineRequest("CNC-02", "New", turn.Id)), HttpStatusCode.BadRequest)).Should().Contain("inactive");
        (await c.GetFromJsonAsync<List<MachineDto>>("/api/machines?activeOnly=true"))!.Should().BeEmpty();

        (await c.DeleteAsync($"/api/machines/{m.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await c.DeleteAsync($"/api/machines/{m.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await c.DeleteAsync($"/api/processes/{turn.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Rejection_reasons_and_terms_are_unique_lists()
    {
        var c = await NewOrg();
        var dent = await Ok<RejectionReasonDto>(await c.PostAsJsonAsync("/api/rejection-reasons", new UpsertRejectionReasonRequest(" Dents ")));
        dent.Name.Should().Be("Dents");
        await Error(await c.PostAsJsonAsync("/api/rejection-reasons", new UpsertRejectionReasonRequest("dents")), HttpStatusCode.Conflict);
        await Ok<RejectionReasonDto>(await c.PutAsJsonAsync($"/api/rejection-reasons/{dent.Id}", new UpsertRejectionReasonRequest("dents", false))); // recase itself
        (await c.GetFromJsonAsync<List<RejectionReasonDto>>("/api/rejection-reasons?activeOnly=true"))!.Should().BeEmpty();
        (await c.DeleteAsync($"/api/rejection-reasons/{dent.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var pay = await Ok<StandardTermDto>(await c.PostAsJsonAsync("/api/terms", new UpsertStandardTermRequest("Payment", "30 days from invoice")));
        await Ok<StandardTermDto>(await c.PostAsJsonAsync("/api/terms", new UpsertStandardTermRequest("Delivery", "Ex-works")));
        await Error(await c.PostAsJsonAsync("/api/terms", new UpsertStandardTermRequest("Payment", "30 DAYS from invoice")), HttpStatusCode.Conflict);
        (await Error(await c.PostAsJsonAsync("/api/terms", new UpsertStandardTermRequest("Other", "x")), HttpStatusCode.BadRequest)).Should().Contain("Kind");
        (await c.GetFromJsonAsync<List<StandardTermDto>>("/api/terms?kind=Payment&activeOnly=true"))!.Should().ContainSingle(t => t.Id == pay.Id);
        (await c.GetFromJsonAsync<List<StandardTermDto>>("/api/terms"))!.Select(t => t.Kind).Should().Equal("Payment", "Delivery");
        (await c.DeleteAsync($"/api/terms/{pay.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task States_are_saved_under_their_official_name()
    {
        var c = await NewOrg();
        (await Ok<CustomerDto>(await c.PostAsJsonAsync("/api/customers", new { name = "Pune Works", state = "mh", country = "India" }))).State.Should().Be("Maharashtra");
        (await Ok<CustomerDto>(await c.PostAsJsonAsync("/api/customers", new { name = "Atlanta Inc", state = "GA", country = "USA" }))).State.Should().Be("GA");
        (await Ok<VendorDto>(await c.PostAsJsonAsync("/api/vendors", new { name = "Chennai Steel", state = "Tamilnadu" }))).State.Should().Be("Tamil Nadu");
        (await Ok<CompanyDto>(await c.PutAsJsonAsync("/api/company", new { name = "Us", state = "27" }))).State.Should().Be("Maharashtra");
    }

    [Fact]
    public async Task Rights_and_tenancy()
    {
        var c = await NewOrg();
        var m = await Ok<MachineDto>(await c.PostAsJsonAsync("/api/machines", new UpsertMachineRequest("M1", "Mill")));
        var r = await Ok<RejectionReasonDto>(await c.PostAsJsonAsync("/api/rejection-reasons", new UpsertRejectionReasonRequest("Rust")));
        var t = await Ok<StandardTermDto>(await c.PostAsJsonAsync("/api/terms", new UpsertStandardTermRequest("Payment", "Advance")));

        var user = await NewUserIn(c, "User");
        (await user.GetAsync("/api/machines")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await user.GetFromJsonAsync<List<StandardTermDto>>("/api/terms"))!.Should().ContainSingle();
        (await user.PostAsJsonAsync("/api/rejection-reasons", new UpsertRejectionReasonRequest("X"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var manager = await NewUserIn(c, "Manager");
        await Ok<MachineDto>(await manager.PostAsJsonAsync("/api/machines", new UpsertMachineRequest("M2", "Drill")));
        (await manager.DeleteAsync($"/api/machines/{m.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await manager.DeleteAsync($"/api/terms/{t.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var other = await NewOrg();
        (await other.GetFromJsonAsync<List<MachineDto>>("/api/machines"))!.Should().BeEmpty();
        (await other.DeleteAsync($"/api/machines/{m.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.PutAsJsonAsync($"/api/rejection-reasons/{r.Id}", new UpsertRejectionReasonRequest("Mine"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.DeleteAsync($"/api/terms/{t.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var process = await Ok<ProcessDto>(await c.PostAsJsonAsync("/api/processes", new UpsertProcessRequest("MILL", "Milling", "In-house", 0m, null)));
        (await other.PostAsJsonAsync("/api/machines", new UpsertMachineRequest("M1", "Theirs", process.Id))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
