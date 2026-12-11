using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>Production › Engineering › Bill of Materials: revisions, costing, sub-assembly loops, work order requirements.</summary>
[Collection(ApiCollection.Name)]
public class BomTests(ApiFactory factory)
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

    private static async Task<ProductDto> Item(HttpClient c, string type, decimal standardCost = 0, string? name = null) =>
        await Ok<ProductDto>(await c.PostAsJsonAsync("/api/products", new UpsertProductRequest(
            "B-" + Guid.NewGuid().ToString("N")[..6], name ?? type, null, 100m, 0, ItemType: type, StandardCost: standardCost)));

    private sealed record Setup(HttpClient C, ProductDto Bracket, ProductDto Plate, ProductDto Bolt, ProcessDto Cut, ProcessDto Weld);

    /// <summary>A bracket (finished good) made of a steel plate (₹50) and bolts (₹2), cut (₹600 / h) then welded (₹900 / h).</summary>
    private async Task<Setup> Masters()
    {
        var c = await NewOrg();
        var bracket = await Item(c, "Finished Good", name: "Bracket");
        var plate = await Item(c, "Raw Material", 50m, "Plate");
        var bolt = await Item(c, "Consumable", 2m, "Bolt");
        var cut = await Ok<ProcessDto>(await c.PostAsJsonAsync("/api/processes", new UpsertProcessRequest("CUT", "Cutting", "In-house", 600m, null)));
        var weld = await Ok<ProcessDto>(await c.PostAsJsonAsync("/api/processes", new UpsertProcessRequest("WELD", "Welding", "In-house", 900m, null)));
        return new Setup(c, bracket, plate, bolt, cut, weld);
    }

    private static UpsertBomRequest Bom(Setup s, decimal plateQty = 0.5m) => new(s.Bracket.Id, null, "Weld as per drawing",
        [new BomLineRequest(s.Plate.Id, plateQty, 10m), new BomLineRequest(s.Bolt.Id, 4m)],
        [new BomOperationRequest(10, s.Cut.Id, 30m, 5m), new BomOperationRequest(20, s.Weld.Id, 0m, 10m)]);

    [Fact]
    public async Task Revisions_are_costed_and_one_is_active_at_a_time()
    {
        var s = await Masters();
        var c = s.C;
        var r1 = await Ok<BomDto>(await c.PostAsJsonAsync("/api/boms", Bom(s)));
        r1.Should().BeEquivalentTo(new { Revision = 1, Status = "Draft", OutputQuantity = 1m, Remarks = "Weld as per drawing" });
        // Plate 0.5 × 1.1 × 50 = 27.50, bolts 4 × 2 = 8; cut (30 + 5) min × 600 / 60 = 350, weld 10 × 900 / 60 = 150.
        r1.Lines.Select(l => l.Amount).Should().Equal(27.5m, 8m);
        r1.Operations.Select(o => o.Cost).Should().Equal(350m, 150m);
        r1.Cost.Should().Be(new BomCostDto(35.5m, 500m, 535.5m, 535.5m));
        (await Error(await c.PostAsJsonAsync("/api/boms", Bom(s)), HttpStatusCode.BadRequest)).Should().Contain("already a draft");

        r1 = await Ok<BomDto>(await c.PostAsync($"/api/boms/{r1.Id}/activate", null));
        r1.Status.Should().Be("Active");
        (await Error(await c.PutAsJsonAsync($"/api/boms/{r1.Id}", Bom(s, 1m)), HttpStatusCode.BadRequest)).Should().Contain("new revision");
        (await Error(await c.DeleteAsync($"/api/boms/{r1.Id}"), HttpStatusCode.BadRequest)).Should().Contain("draft");

        // Revision 2 starts as a copy; changing and activating it makes revision 1 obsolete.
        var r2 = await Ok<BomDto>(await c.PostAsync($"/api/boms/{r1.Id}/revise", null));
        r2.Should().BeEquivalentTo(new { Revision = 2, Status = "Draft" });
        r2.Lines.Should().HaveCount(2);
        r2.Operations.Select(o => o.Sequence).Should().Equal(10, 20);
        (await Error(await c.PostAsync($"/api/boms/{r1.Id}/revise", null), HttpStatusCode.BadRequest)).Should().Contain("Revision 2");
        r2 = await Ok<BomDto>(await c.PutAsJsonAsync($"/api/boms/{r2.Id}", Bom(s, 0.6m)));
        r2 = await Ok<BomDto>(await c.PostAsync($"/api/boms/{r2.Id}/activate", null));
        r2.Revisions.Select(r => (r.Revision, r.Status)).Should().Equal((2, "Active"), (1, "Obsolete"));
        var list = (await c.GetFromJsonAsync<PagedResult<BomSummaryDto>>($"/api/boms?productId={s.Bracket.Id}"))!;
        list.Items.Select(b => (b.Revision, b.Status, b.Components, b.Operations)).Should().Equal((2, "Active", 2, 2), (1, "Obsolete", 2, 2));
        (await c.GetFromJsonAsync<PagedResult<BomSummaryDto>>("/api/boms?status=Active&search=brack"))!.Items.Should().ContainSingle();

        // A work order for 3 takes 0.6 × 1.1 × 3 = 1.98 → 2 plates and 12 bolts.
        var need = (await c.GetFromJsonAsync<BomRequirementDto>($"/api/boms/requirements?productId={s.Bracket.Id}&quantity=3"))!;
        need.Revision.Should().Be(2);
        need.Lines.Select(l => (l.Sku, l.Exact, l.Quantity)).Should().Equal((s.Plate.Sku, 1.98m, 2), (s.Bolt.Sku, 12m, 12));
        (await c.GetAsync($"/api/boms/requirements?productId={s.Plate.Id}&quantity=1")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Things on a BOM can't be deleted; a draft can.
        (await Error(await c.DeleteAsync($"/api/products/{s.Plate.Id}"), HttpStatusCode.Conflict)).Should().Contain("Deactivate");
        (await Error(await c.DeleteAsync($"/api/products/{s.Bracket.Id}"), HttpStatusCode.Conflict)).Should().Contain("Deactivate");
        (await c.GetFromJsonAsync<List<ProcessDto>>("/api/processes"))!.Single(p => p.Code == "CUT").BomCount.Should().Be(2);
        (await Error(await c.DeleteAsync($"/api/processes/{s.Cut.Id}"), HttpStatusCode.Conflict)).Should().Contain("2 bill(s)");
        var r3 = await Ok<BomDto>(await c.PostAsync($"/api/boms/{r2.Id}/revise", null));
        (await c.DeleteAsync($"/api/boms/{r3.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        r2 = await Ok<BomDto>(await c.PostAsync($"/api/boms/{r2.Id}/obsolete", null));
        r2.Status.Should().Be("Obsolete");
        (await c.GetAsync($"/api/boms/requirements?productId={s.Bracket.Id}&quantity=1")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Bad_boms_are_refused_including_an_item_inside_its_own_tree()
    {
        var s = await Masters();
        var c = s.C;
        (await Error(await c.PostAsJsonAsync("/api/boms", Bom(s) with { ProductId = s.Plate.Id }), HttpStatusCode.BadRequest)).Should().Contain("raw material");
        (await Error(await c.PostAsJsonAsync("/api/boms", Bom(s) with { Lines = [new BomLineRequest(s.Bracket.Id, 1m)] }), HttpStatusCode.BadRequest))
            .Should().Contain("itself");
        (await Error(await c.PostAsJsonAsync("/api/boms", Bom(s) with { Lines = [new BomLineRequest(s.Plate.Id, 1m), new BomLineRequest(s.Plate.Id, 2m)] }),
            HttpStatusCode.BadRequest)).Should().Contain("only once");
        (await Error(await c.PostAsJsonAsync("/api/boms", Bom(s) with
        {
            Operations = [new BomOperationRequest(10, s.Cut.Id, 0, 1), new BomOperationRequest(10, s.Weld.Id, 0, 1)],
        }), HttpStatusCode.BadRequest)).Should().Contain("sequence");
        (await Error(await c.PostAsJsonAsync("/api/boms", Bom(s) with { Lines = [] }), HttpStatusCode.BadRequest)).Should().Contain("component");
        (await c.PostAsJsonAsync("/api/boms", Bom(s) with { Lines = [new BomLineRequest(s.Plate.Id, 0m)] })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await Ok<ProcessDto>(await c.PutAsJsonAsync($"/api/processes/{s.Weld.Id}", new UpsertProcessRequest("WELD", "Welding", "In-house", 900m, null, false)));
        (await Error(await c.PostAsJsonAsync("/api/boms", Bom(s)), HttpStatusCode.BadRequest)).Should().Contain("WELD is inactive");

        // Frame (semi-finished) is made of the bracket; the bracket then can't be made of the frame.
        var frame = await Item(c, "Semi-Finished", name: "Frame");
        var frameBom = await Ok<BomDto>(await c.PostAsJsonAsync("/api/boms", new UpsertBomRequest(frame.Id, 2m, null, [new BomLineRequest(s.Bracket.Id, 2m)])));
        await Ok<BomDto>(await c.PostAsync($"/api/boms/{frameBom.Id}/activate", null));
        (await Error(await c.PostAsJsonAsync("/api/boms", new UpsertBomRequest(s.Bracket.Id, null, null, [new BomLineRequest(frame.Id, 1m)])),
            HttpStatusCode.BadRequest)).Should().Contain($"from {s.Bracket.Sku} itself");

        // A bracket BOM made of plate is fine, and the frame's BOM shows the bracket as a sub-assembly once that is active.
        var bracketBom = await Ok<BomDto>(await c.PostAsJsonAsync("/api/boms", new UpsertBomRequest(s.Bracket.Id, null, null, [new BomLineRequest(s.Plate.Id, 1m)])));
        await Ok<BomDto>(await c.PostAsync($"/api/boms/{bracketBom.Id}/activate", null));
        (await c.GetFromJsonAsync<BomDto>($"/api/boms/{frameBom.Id}"))!.Lines.Single().SubAssemblyBomId.Should().Be(bracketBom.Id);
        // Per unit: a batch of 2 frames costs 2 brackets at standard cost 0.
        (await c.GetFromJsonAsync<BomDto>($"/api/boms/{frameBom.Id}"))!.Cost.PerUnit.Should().Be(0m);
    }

    [Fact]
    public async Task Rights_and_tenancy()
    {
        var s = await Masters();
        var c = s.C;
        var bom = await Ok<BomDto>(await c.PostAsJsonAsync("/api/boms", Bom(s)));
        // A User reads; a Manager writes and activates but can't delete.
        var user = await NewUserIn(c, "User");
        (await user.GetFromJsonAsync<PagedResult<BomSummaryDto>>("/api/boms"))!.Items.Should().ContainSingle();
        (await user.GetFromJsonAsync<List<ProcessDto>>("/api/processes"))!.Should().HaveCount(2);
        (await user.PostAsJsonAsync("/api/boms", Bom(s))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await user.PostAsync($"/api/boms/{bom.Id}/activate", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var manager = await NewUserIn(c, "Manager");
        await Ok<BomDto>(await manager.PostAsync($"/api/boms/{bom.Id}/activate", null));
        (await manager.GetFromJsonAsync<BomRequirementDto>($"/api/boms/requirements?productId={s.Bracket.Id}&quantity=1"))!.Lines.Should().HaveCount(2);
        var draft = await Ok<BomDto>(await manager.PostAsync($"/api/boms/{bom.Id}/revise", null));
        (await manager.DeleteAsync($"/api/boms/{draft.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var other = await NewOrg();
        (await other.GetAsync($"/api/boms/{bom.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.GetFromJsonAsync<PagedResult<BomSummaryDto>>("/api/boms"))!.Items.Should().BeEmpty();
        (await other.PostAsJsonAsync("/api/boms", Bom(s))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
