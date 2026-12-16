using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using Erp.Api.Services;
using Erp.Api.Domain;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>Sales quotations: approval, then won (a Customer P.O. made from it) or lost (ROADMAP.md Phase 2).</summary>
[Collection(ApiCollection.Name)]
public class QuotationTests(ApiFactory factory)
{
    private const string Pw = "Passw0rd!";
    private static DateOnly Today => TimeProvider.System.BusinessDate();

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

    private sealed record Setup(HttpClient C, Guid Customer, Guid Item);

    private async Task<Setup> Arrange()
    {
        var c = await NewOrg();
        var item = await Ok<ProductDto>(await c.PostAsJsonAsync("/api/products",
            new UpsertProductRequest("QT-" + Guid.NewGuid().ToString("N")[..5], "Valve", null, 500m, 0, TaxRate: 18m)));
        var cust = await Ok<CustomerDto>(await c.PostAsJsonAsync("/api/customers", new UpsertCustomerRequest("Acme " + Guid.NewGuid().ToString("N")[..4],
            null, null, null)));
        return new Setup(c, cust.Id, item.Id);
    }

    private static UpsertQuotationRequest Req(Setup s, int qty = 10, decimal rate = 450m) =>
        new(s.Customer, null, Today.AddDays(30), "RFQ-9", "30 days", "Ex works", null, [new QuotationLineRequest(s.Item, qty, rate)]);

    private static async Task<QuotationDto> Authorized(Setup s)
    {
        var q = await Ok<QuotationDto>(await s.C.PostAsJsonAsync("/api/quotations", Req(s)));
        await Ok<ApprovalResultDto>(await s.C.PostAsync($"/api/approvals/quotation/{q.Id}/approve", null));
        return (await s.C.GetFromJsonAsync<QuotationDto>($"/api/quotations/{q.Id}"))!;
    }

    private static UpsertCustomerPoRequest PoFrom(Setup s, QuotationDto q, string no = "ACME/1") =>
        new(s.Customer, no, null, null, null, q.Lines.Select(l => new CustomerPoLineRequest(l.ProductId, l.Quantity, l.Rate, l.TaxRate)).ToList(), q.Id);

    [Fact]
    public async Task A_quotation_is_authorized_then_won_by_a_customer_po()
    {
        var s = await Arrange();
        var q = await Ok<QuotationDto>(await s.C.PostAsJsonAsync("/api/quotations", Req(s)));
        q.Number.Should().Be($"QT/001/{FinancialYear.Label(Today)}");
        q.Should().BeEquivalentTo(new { Status = "Open", ApprovalStatus = "Pending", SubTotal = 4500m, TaxTotal = 810m, GrandTotal = 5310m,
            EnquiryRef = "RFQ-9", PaymentTerms = "30 days", IsExpired = false, CreatedBy = "Owner" });
        q.Lines.Should().ContainSingle(l => l.TaxRate == 18 && l.Amount == 4500);

        (await s.C.GetFromJsonAsync<List<PendingApprovalDto>>("/api/approvals/pending?type=quotation"))!
            .Should().ContainSingle(p => p.Id == q.Id && p.Route == $"/sales/quotations/{q.Id}" && p.Amount == 5310);
        // Not authorized yet: no P.O. can be made from it.
        (await s.C.PostAsJsonAsync("/api/customer-pos", PoFrom(s, q))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Rejected → changed → pending again → authorized; then it can't be edited or deleted.
        (await s.C.PostAsJsonAsync($"/api/approvals/quotation/{q.Id}/reject", new RejectRequest("Rate too low"))).EnsureSuccessStatusCode();
        (await s.C.GetFromJsonAsync<QuotationDto>($"/api/quotations/{q.Id}"))!.Should()
            .BeEquivalentTo(new { ApprovalStatus = "Rejected", ApprovalRemarks = "Rate too low", ApprovedBy = "Owner" });
        (await Ok<QuotationDto>(await s.C.PutAsJsonAsync($"/api/quotations/{q.Id}", Req(s, rate: 480m)))).ApprovalStatus.Should().Be("Pending");
        await Ok<ApprovalResultDto>(await s.C.PostAsync($"/api/approvals/quotation/{q.Id}/approve", null));
        q = (await s.C.GetFromJsonAsync<QuotationDto>($"/api/quotations/{q.Id}"))!;
        q.GrandTotal.Should().Be(5664m);
        (await s.C.PutAsJsonAsync($"/api/quotations/{q.Id}", Req(s))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await s.C.DeleteAsync($"/api/quotations/{q.Id}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Won: the P.O. refers to it; a second P.O. from it is refused; deleting the draft P.O. re-opens it.
        var po = await Ok<CustomerPoDto>(await s.C.PostAsJsonAsync("/api/customer-pos", PoFrom(s, q)));
        po.QuotationId.Should().Be(q.Id);
        po.QuotationNumber.Should().Be(q.Number);
        var won = (await s.C.GetFromJsonAsync<QuotationDto>($"/api/quotations/{q.Id}"))!;
        won.Status.Should().Be("Won");
        won.ClosedAt.Should().NotBeNull();
        won.CustomerPos.Should().ContainSingle(p => p.Id == po.Id && p.Number == po.Number);
        (await s.C.PostAsJsonAsync("/api/customer-pos", PoFrom(s, q, "ACME/2"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await s.C.PostAsJsonAsync($"/api/quotations/{q.Id}/lost", new MarkQuotationLostRequest("Too late"))).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);

        (await s.C.DeleteAsync($"/api/customer-pos/{po.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await s.C.GetFromJsonAsync<QuotationDto>($"/api/quotations/{q.Id}"))!.Should().BeEquivalentTo(new { Status = "Open", ClosedAt = (DateTime?)null });
    }

    [Fact]
    public async Task A_quotation_can_be_lost_and_is_checked()
    {
        var s = await Arrange();
        async Task Refused(UpsertQuotationRequest r, string because) =>
            (await s.C.PostAsJsonAsync("/api/quotations", r)).StatusCode.Should().Be(HttpStatusCode.BadRequest, because);
        await Refused(Req(s) with { ValidUntil = Today.AddDays(-1) }, "valid until before the date");
        await Refused(Req(s) with { QuoteDate = Today.AddDays(1) }, "a future date");
        await Refused(Req(s) with { Lines = [new(s.Item, 1, 1m), new(s.Item, 2, 1m)] }, "an item twice");

        var q = await Authorized(s);
        var other = await Ok<CustomerDto>(await s.C.PostAsJsonAsync("/api/customers", new UpsertCustomerRequest("Beta", null, null, null)));
        (await s.C.PostAsJsonAsync("/api/customer-pos", PoFrom(s, q) with { CustomerId = other.Id })).StatusCode
            .Should().Be(HttpStatusCode.BadRequest, "the quotation is for another customer");

        var lost = await Ok<QuotationDto>(await s.C.PostAsJsonAsync($"/api/quotations/{q.Id}/lost", new MarkQuotationLostRequest("Went with a cheaper vendor")));
        lost.Should().BeEquivalentTo(new { Status = "Lost", LostReason = "Went with a cheaper vendor" });
        (await s.C.PostAsJsonAsync("/api/customer-pos", PoFrom(s, q))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await s.C.GetFromJsonAsync<PagedResult<QuotationSummaryDto>>("/api/quotations?status=Lost"))!.Items
            .Should().ContainSingle(x => x.Id == q.Id);
        (await s.C.DeleteAsync($"/api/customers/{s.Customer}")).StatusCode.Should().Be(HttpStatusCode.Conflict, "it has a quotation");
    }

    [Fact]
    public async Task Rights_and_tenancy()
    {
        var s = await Arrange();
        var user = await NewUserIn(s.C, "User");
        var draft = await Ok<QuotationDto>(await user.PostAsJsonAsync("/api/quotations", Req(s)));   // users quote (VRWU)
        (await user.DeleteAsync($"/api/quotations/{draft.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await user.PostAsync($"/api/approvals/quotation/{draft.Id}/approve", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var manager = await NewUserIn(s.C, "Manager");
        (await manager.PostAsync($"/api/approvals/quotation/{draft.Id}/approve", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await manager.DeleteAsync($"/api/quotations/{draft.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await s.C.DeleteAsync($"/api/quotations/{draft.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var q = await Authorized(s);
        var stranger = await NewOrg();
        (await stranger.GetAsync($"/api/quotations/{q.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await stranger.GetFromJsonAsync<PagedResult<QuotationSummaryDto>>("/api/quotations"))!.Items.Should().BeEmpty();
        (await stranger.PostAsync($"/api/approvals/quotation/{q.Id}/approve", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
