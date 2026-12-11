using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>Master › Vendors: CRUD, normalisation, validation, tenant isolation and default role rights.</summary>
[Collection(ApiCollection.Name)]
public class VendorTests(ApiFactory factory)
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
        (await owner.PostAsJsonAsync("/api/users", new CreateUserRequest(email, role, Pw, role)))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        var c = factory.CreateClient();
        var auth = (await (await c.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, Pw)))
            .Content.ReadFromJsonAsync<AuthResponse>())!;
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return c;
    }

    private static async Task<VendorDto> AddVendor(HttpClient c, string name, string? city = null, string? gstin = null)
    {
        var res = await c.PostAsJsonAsync("/api/vendors", new UpsertVendorRequest(name, City: city, TaxId: gstin));
        res.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await res.Content.ReadFromJsonAsync<VendorDto>())!;
    }

    [Fact]
    public async Task Vendor_details_are_saved_trimmed_and_upper_cased_then_updated()
    {
        var c = await NewOrg();
        var res = await c.PostAsJsonAsync("/api/vendors", new UpsertVendorRequest(
            "  Steel Mart  ", ContactPerson: "Ravi", Email: "sales@steelmart.in", Phone: "  ", TaxId: "27aaaaa0000a1z5",
            Pan: "abcde1234f", Address: "Plot 4, MIDC", City: "Pune", State: "Maharashtra", PostalCode: "411019",
            Country: "India", PaymentTermsDays: 45, BankName: "HDFC Bank", BankAccountNo: "50100123456789",
            BankIfsc: "hdfc0001234", Notes: "Delivers on Tuesdays"));
        res.StatusCode.Should().Be(HttpStatusCode.Created);
        res.Headers.Location!.ToString().Should().Contain("/api/vendors/");
        var v = (await res.Content.ReadFromJsonAsync<VendorDto>())!;

        v.Name.Should().Be("Steel Mart");
        v.Phone.Should().BeNull();
        v.TaxId.Should().Be("27AAAAA0000A1Z5");
        v.Pan.Should().Be("ABCDE1234F");
        v.BankIfsc.Should().Be("HDFC0001234");
        v.PaymentTermsDays.Should().Be(45);

        var stored = (await c.GetFromJsonAsync<VendorDto>($"/api/vendors/{v.Id}"))!;
        stored.Should().BeEquivalentTo(v);

        var put = await c.PutAsJsonAsync($"/api/vendors/{v.Id}", new UpsertVendorRequest("Steel Mart Pvt Ltd", City: "Mumbai"));
        put.StatusCode.Should().Be(HttpStatusCode.OK);
        var updated = (await put.Content.ReadFromJsonAsync<VendorDto>())!;
        updated.Name.Should().Be("Steel Mart Pvt Ltd");
        updated.City.Should().Be("Mumbai");
        updated.BankAccountNo.Should().BeNull(); // a PUT replaces every field
    }

    [Fact]
    public async Task Vendors_search_by_name_city_or_gstin_page_and_delete()
    {
        var c = await NewOrg();
        var alpha = await AddVendor(c, "Alpha Castings", city: "Pune");
        await AddVendor(c, "Beta Bearings", city: "Chennai", gstin: "33BBBBB1111B1Z1");
        await AddVendor(c, "Gamma Steel", city: "Pune");

        (await c.GetFromJsonAsync<PagedResult<VendorDto>>("/api/vendors?search=pune"))!
            .Items.Select(x => x.Name).Should().Equal("Alpha Castings", "Gamma Steel");
        (await c.GetFromJsonAsync<PagedResult<VendorDto>>("/api/vendors?search=33bbb"))!
            .Items.Should().ContainSingle().Which.Name.Should().Be("Beta Bearings");

        var page2 = (await c.GetFromJsonAsync<PagedResult<VendorDto>>("/api/vendors?page=2&pageSize=2"))!;
        page2.Total.Should().Be(3);
        page2.Items.Should().ContainSingle().Which.Name.Should().Be("Gamma Steel");

        (await c.DeleteAsync($"/api/vendors/{alpha.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await c.GetAsync($"/api/vendors/{alpha.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await c.DeleteAsync($"/api/vendors/{alpha.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    public static TheoryData<UpsertVendorRequest> InvalidVendors => new()
    {
        new UpsertVendorRequest(""),
        new UpsertVendorRequest("X", Email: "not-an-email"),
        new UpsertVendorRequest("X", Pan: "12345ABCDE"),
        new UpsertVendorRequest("X", BankIfsc: "HDFC1001234"),   // 5th character must be 0
        new UpsertVendorRequest("X", BankAccountNo: "12-34-56"),
        new UpsertVendorRequest("X", PaymentTermsDays: -1),
        new UpsertVendorRequest(new string('n', 201)),
    };

    [Theory, MemberData(nameof(InvalidVendors))]
    public async Task Invalid_vendor_details_are_rejected(UpsertVendorRequest req)
    {
        var c = await NewOrg();
        (await c.PostAsJsonAsync("/api/vendors", req)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Vendor_of_another_organization_is_invisible()
    {
        var a = await NewOrg();
        var b = await NewOrg();
        var mine = await AddVendor(a, "Private Vendor");

        (await b.GetAsync($"/api/vendors/{mine.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await b.PutAsJsonAsync($"/api/vendors/{mine.Id}", new UpsertVendorRequest("Hijacked")))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await b.DeleteAsync($"/api/vendors/{mine.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await b.GetFromJsonAsync<PagedResult<VendorDto>>("/api/vendors"))!.Total.Should().Be(0);
        (await a.GetFromJsonAsync<VendorDto>($"/api/vendors/{mine.Id}"))!.Name.Should().Be("Private Vendor");
    }

    [Fact]
    public async Task Manager_adds_and_edits_vendors_but_cannot_delete_them()
    {
        var owner = await NewOrg();
        var manager = await NewUserIn(owner, "Manager");
        var v = await AddVendor(manager, "By Manager");
        (await manager.PutAsJsonAsync($"/api/vendors/{v.Id}", new UpsertVendorRequest("By Manager 2")))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await manager.DeleteAsync($"/api/vendors/{v.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task User_role_has_no_vendor_access_by_default()
    {
        var owner = await NewOrg();
        var user = await NewUserIn(owner, "User");
        (await user.GetAsync("/api/vendors")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await user.PostAsJsonAsync("/api/vendors", new UpsertVendorRequest("Nope")))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Vendors_page_is_implemented_in_the_menu()
    {
        var c = await NewOrg();
        var me = (await c.GetFromJsonAsync<MyPermissionsDto>("/api/me/permissions"))!;
        me.Pages.Single(p => p.PageKey == "vendors").IsImplemented.Should().BeTrue();
    }
}
