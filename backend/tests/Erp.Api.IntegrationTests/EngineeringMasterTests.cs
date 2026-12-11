using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>Master › Engineering › Materials and Processes (ROADMAP.md Phase 3).</summary>
[Collection(ApiCollection.Name)]
public class EngineeringMasterTests(ApiFactory factory)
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

    private static UpsertProductRequest Item(Guid? material) =>
        new("EM-" + Guid.NewGuid().ToString("N")[..6], "Shaft", null, 100m, 0, MaterialId: material);

    [Fact]
    public async Task Materials_are_named_on_items_and_protected_while_in_use()
    {
        var c = await NewOrg();
        var en8 = await Ok<MaterialDto>(await c.PostAsJsonAsync("/api/materials",
            new UpsertMaterialRequest(" en8 ", "Medium carbon steel", "IS 1570", 7.85m)));
        en8.Should().BeEquivalentTo(new { Code = "EN8", Name = "Medium carbon steel", Specification = "IS 1570", Density = 7.85m, IsActive = true, ItemCount = 0 });
        (await Error(await c.PostAsJsonAsync("/api/materials", new UpsertMaterialRequest("EN8", "Again", null, null)), HttpStatusCode.Conflict))
            .Should().Contain("already exists");
        (await c.PostAsJsonAsync("/api/materials", new UpsertMaterialRequest("X", "Bad", null, 0m))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // An item made of EN8 shows its code; a recode follows (item lists included).
        var shaft = await Ok<ProductDto>(await c.PostAsJsonAsync("/api/products", Item(en8.Id)));
        (shaft.MaterialId, shaft.Material).Should().Be((en8.Id, "EN8"));
        await c.GetAsync($"/api/products?search={shaft.Sku}");
        await Ok<MaterialDto>(await c.PutAsJsonAsync($"/api/materials/{en8.Id}", new UpsertMaterialRequest("EN8D", "Medium carbon steel", "IS 1570", 7.85m)));
        (await c.GetFromJsonAsync<PagedResult<ProductDto>>($"/api/products?search={shaft.Sku}"))!.Items.Single().Material.Should().Be("EN8D");
        (await c.GetFromJsonAsync<StockItemDetailsDto>($"/api/stock/details/{shaft.Id}"))!.Item.Material.Should().Be("EN8D");
        (await Error(await c.PostAsJsonAsync("/api/products", Item(Guid.NewGuid())), HttpStatusCode.NotFound)).Should().Contain("Material");

        // Inactive: stays on its item, refused for a new one. In use: can't be deleted.
        await Ok<MaterialDto>(await c.PutAsJsonAsync($"/api/materials/{en8.Id}", new UpsertMaterialRequest("EN8D", "Medium carbon steel", null, null, false)));
        (await Error(await c.PostAsJsonAsync("/api/products", Item(en8.Id)), HttpStatusCode.BadRequest)).Should().Contain("inactive");
        await Ok<ProductDto>(await c.PutAsJsonAsync($"/api/products/{shaft.Id}", Item(en8.Id) with { Sku = shaft.Sku, Name = "Shaft 2" }));
        (await c.GetFromJsonAsync<List<MaterialDto>>("/api/materials"))!.Single().ItemCount.Should().Be(1);
        (await c.GetFromJsonAsync<List<MaterialDto>>("/api/materials?activeOnly=true"))!.Should().BeEmpty();
        (await Error(await c.DeleteAsync($"/api/materials/{en8.Id}"), HttpStatusCode.Conflict)).Should().Contain("1 item(s)");
        await Ok<ProductDto>(await c.PutAsJsonAsync($"/api/products/{shaft.Id}", Item(null) with { Sku = shaft.Sku }));
        (await c.DeleteAsync($"/api/materials/{en8.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Processes_have_a_kind_and_an_hourly_rate()
    {
        var c = await NewOrg();
        var turn = await Ok<ProcessDto>(await c.PostAsJsonAsync("/api/processes",
            new UpsertProcessRequest("turn", "CNC turning", "In-house", 650.456m, "Lathe LT-2")));
        turn.Should().BeEquivalentTo(new { Code = "TURN", Kind = "In-house", HourlyRate = 650.46m, Description = "Lathe LT-2" });
        await Ok<ProcessDto>(await c.PostAsJsonAsync("/api/processes", new UpsertProcessRequest("HT", "Heat treatment", "Subcontract", 0m, null)));
        (await Error(await c.PostAsJsonAsync("/api/processes", new UpsertProcessRequest("PAINT", "Painting", "Outside", 0m, null)), HttpStatusCode.BadRequest))
            .Should().Contain("Kind");
        (await Error(await c.PostAsJsonAsync("/api/processes", new UpsertProcessRequest("Turn", "Dup", "In-house", 1m, null)), HttpStatusCode.Conflict))
            .Should().Contain("already exists");
        await Ok<ProcessDto>(await c.PutAsJsonAsync($"/api/processes/{turn.Id}", new UpsertProcessRequest("TURN", "CNC turning", "In-house", 700m, null, false)));
        (await c.GetFromJsonAsync<List<ProcessDto>>("/api/processes"))!.Select(p => p.Code).Should().Equal("HT", "TURN");
        (await c.GetFromJsonAsync<List<ProcessDto>>("/api/processes?activeOnly=true"))!.Select(p => p.Code).Should().Equal("HT");
        (await c.DeleteAsync($"/api/processes/{turn.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Rights_and_tenancy()
    {
        var c = await NewOrg();
        var m = await Ok<MaterialDto>(await c.PostAsJsonAsync("/api/materials", new UpsertMaterialRequest("SS304", "Stainless steel", null, 8m)));
        var user = await NewUserIn(c, "User");
        (await user.GetFromJsonAsync<List<MaterialDto>>("/api/materials"))!.Should().ContainSingle();
        (await user.GetAsync("/api/processes")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await user.PostAsJsonAsync("/api/materials", new UpsertMaterialRequest("A", "A", null, null))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await user.PostAsJsonAsync("/api/processes", new UpsertProcessRequest("A", "A", "In-house", 0m, null))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var manager = await NewUserIn(c, "Manager");
        await Ok<ProcessDto>(await manager.PostAsJsonAsync("/api/processes", new UpsertProcessRequest("MILL", "Milling", "In-house", 500m, null)));
        (await manager.DeleteAsync($"/api/materials/{m.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var other = await NewOrg();
        (await other.GetFromJsonAsync<List<MaterialDto>>("/api/materials"))!.Should().BeEmpty();
        (await other.GetFromJsonAsync<List<ProcessDto>>("/api/processes"))!.Should().BeEmpty();
        (await Error(await other.PostAsJsonAsync("/api/products", Item(m.Id)), HttpStatusCode.NotFound)).Should().Contain("Material");
    }
}
