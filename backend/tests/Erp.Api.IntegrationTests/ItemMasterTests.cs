using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>Master › Inventory › Categories and HSN / SAC codes, and how items use them (ROADMAP.md Phase 3).</summary>
[Collection(ApiCollection.Name)]
public class ItemMasterTests(ApiFactory factory)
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

    private static UpsertProductRequest Item(string sku, string? category = null, string? hsn = null, decimal tax = 18) =>
        new(sku, "Item " + sku, category, 100m, 0, HsnCode: hsn, TaxRate: tax);

    private static string Sku() => "IM-" + Guid.NewGuid().ToString("N")[..6];

    [Fact]
    public async Task Items_fill_the_category_master_and_a_rename_or_deactivation_follows_through()
    {
        var c = await NewOrg();
        // A new name on an item adds it; the same name in another case reuses the master's spelling.
        var a = await Ok<ProductDto>(await c.PostAsJsonAsync("/api/products", Item(Sku(), "Castings")));
        var b = await Ok<ProductDto>(await c.PostAsJsonAsync("/api/products", Item(Sku(), "  castings ")));
        b.Category.Should().Be("Castings");
        var list = (await c.GetFromJsonAsync<List<ItemCategoryDto>>("/api/item-categories"))!;
        list.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Name = "Castings", IsActive = true, ItemCount = 2 });
        (await Error(await c.PostAsJsonAsync("/api/item-categories", new UpsertItemCategoryRequest("CASTINGS", null)), HttpStatusCode.Conflict))
            .Should().Contain("already exists");

        // Renaming writes the new name to the items (and the cached item list).
        await c.GetAsync("/api/products?search=" + a.Sku);
        var cat = list[0];
        await Ok<ItemCategoryDto>(await c.PutAsJsonAsync($"/api/item-categories/{cat.Id}", new UpsertItemCategoryRequest("Grey castings", "Unmachined")));
        (await c.GetFromJsonAsync<ProductDto>($"/api/products/{a.Id}"))!.Category.Should().Be("Grey castings");
        (await c.GetFromJsonAsync<PagedResult<ProductDto>>("/api/products?search=" + a.Sku))!.Items.Single().Category.Should().Be("Grey castings");

        // Inactive: kept on its items, refused for others; in use: can't be deleted.
        await Ok<ItemCategoryDto>(await c.PutAsJsonAsync($"/api/item-categories/{cat.Id}", new UpsertItemCategoryRequest("Grey castings", null, false)));
        (await Error(await c.PostAsJsonAsync("/api/products", Item(Sku(), "grey castings")), HttpStatusCode.BadRequest)).Should().Contain("inactive");
        await Ok<ProductDto>(await c.PutAsJsonAsync($"/api/products/{a.Id}", Item(a.Sku, "Grey castings") with { Name = "Renamed" }));
        (await c.GetFromJsonAsync<List<ItemCategoryDto>>("/api/item-categories?activeOnly=true"))!.Should().BeEmpty();
        (await Error(await c.DeleteAsync($"/api/item-categories/{cat.Id}"), HttpStatusCode.Conflict)).Should().Contain("2 item(s)");

        var spare = await Ok<ItemCategoryDto>(await c.PostAsJsonAsync("/api/item-categories", new UpsertItemCategoryRequest("Spares", null)));
        (await c.DeleteAsync($"/api/item-categories/{spare.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Hsn_codes_carry_the_gst_rate_and_changes_can_be_applied_to_items()
    {
        var c = await NewOrg();
        // An item's new code joins the master at the item's GST rate; 99… codes are SAC.
        var bolt = await Ok<ProductDto>(await c.PostAsJsonAsync("/api/products", Item(Sku(), hsn: "7318", tax: 18)));
        await Ok<ProductDto>(await c.PostAsJsonAsync("/api/products", Item(Sku(), hsn: "998898", tax: 18)));
        (await Error(await c.PostAsJsonAsync("/api/products", Item(Sku(), hsn: "73AB")), HttpStatusCode.BadRequest)).Should().Contain("4 to 8 digits");
        var codes = (await c.GetFromJsonAsync<List<HsnCodeDto>>("/api/hsn-codes"))!;
        codes.Select(h => (h.Code, h.Kind, h.TaxRate, h.ItemCount)).Should().Equal(("7318", "HSN", 18m, 1), ("998898", "SAC", 18m, 1));
        (await c.GetFromJsonAsync<List<HsnCodeDto>>("/api/hsn-codes?search=9988"))!.Should().ContainSingle();

        var created = await Ok<HsnCodeDto>(await c.PostAsJsonAsync("/api/hsn-codes", new UpsertHsnCodeRequest("8481", null, "Taps and valves", 18m)));
        created.Kind.Should().Be("HSN");
        (await Error(await c.PostAsJsonAsync("/api/hsn-codes", new UpsertHsnCodeRequest("8481", null, null, 12m)), HttpStatusCode.Conflict))
            .Should().Contain("already exists");
        (await c.PostAsJsonAsync("/api/hsn-codes", new UpsertHsnCodeRequest("84", null, null, 12m))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await c.PostAsJsonAsync("/api/hsn-codes", new UpsertHsnCodeRequest("8482", "XYZ", null, 12m))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // A rate change without "apply" leaves items alone; with it, their GST follows. A code change follows to the items.
        var h7318 = codes[0];
        await Ok<HsnCodeDto>(await c.PutAsJsonAsync($"/api/hsn-codes/{h7318.Id}", new UpsertHsnCodeRequest("7318", null, "Screws, bolts", 12m)));
        (await c.GetFromJsonAsync<ProductDto>($"/api/products/{bolt.Id}"))!.TaxRate.Should().Be(18m);
        await Ok<HsnCodeDto>(await c.PutAsJsonAsync($"/api/hsn-codes/{h7318.Id}",
            new UpsertHsnCodeRequest("73181500", null, "Screws, bolts", 12m, ApplyToItems: true)));
        var after = (await c.GetFromJsonAsync<ProductDto>($"/api/products/{bolt.Id}"))!;
        (after.HsnCode, after.TaxRate).Should().Be(("73181500", 12m));

        // Inactive codes can't go on items; codes in use can't be deleted.
        await Ok<HsnCodeDto>(await c.PutAsJsonAsync($"/api/hsn-codes/{created.Id}", new UpsertHsnCodeRequest("8481", null, null, 18m, IsActive: false)));
        (await Error(await c.PostAsJsonAsync("/api/products", Item(Sku(), hsn: "8481")), HttpStatusCode.BadRequest)).Should().Contain("inactive");
        (await Error(await c.DeleteAsync($"/api/hsn-codes/{h7318.Id}"), HttpStatusCode.Conflict)).Should().Contain("1 item(s)");
        (await c.DeleteAsync($"/api/hsn-codes/{created.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Rights_and_tenancy()
    {
        var c = await NewOrg();
        await Ok<ProductDto>(await c.PostAsJsonAsync("/api/products", Item(Sku(), "Forgings", "7326")));
        // A User reads both lists (for the item form) but can't change them; a Manager adds but can't delete.
        var user = await NewUserIn(c, "User");
        (await user.GetFromJsonAsync<List<ItemCategoryDto>>("/api/item-categories"))!.Should().ContainSingle();
        (await user.GetFromJsonAsync<List<HsnCodeDto>>("/api/hsn-codes"))!.Should().ContainSingle();
        (await user.PostAsJsonAsync("/api/item-categories", new UpsertItemCategoryRequest("X", null))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await user.PostAsJsonAsync("/api/hsn-codes", new UpsertHsnCodeRequest("1234", null, null, 5m))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var manager = await NewUserIn(c, "Manager");
        var x = await Ok<ItemCategoryDto>(await manager.PostAsJsonAsync("/api/item-categories", new UpsertItemCategoryRequest("Sheet metal", null)));
        (await manager.DeleteAsync($"/api/item-categories/{x.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var other = await NewOrg();
        (await other.GetFromJsonAsync<List<ItemCategoryDto>>("/api/item-categories"))!.Should().BeEmpty();
        (await other.GetFromJsonAsync<List<HsnCodeDto>>("/api/hsn-codes"))!.Should().BeEmpty();
        (await other.DeleteAsync($"/api/item-categories/{x.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        // The same names are free in another organization.
        await Ok<ProductDto>(await other.PostAsJsonAsync("/api/products", Item(Sku(), "Forgings", "7326")));
    }
}
