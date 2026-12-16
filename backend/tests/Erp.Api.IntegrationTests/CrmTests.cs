using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Erp.Api.Contracts;
using Erp.Api.Services;
using Erp.Api.Domain;
using FluentAssertions;

namespace Erp.Api.IntegrationTests;

/// <summary>Before the quotation (ROADMAP.md Phase 2): Lead → Customer Enquiry → Feasibility Study → Quotation, and checklists.</summary>
[Collection(ApiCollection.Name)]
public class CrmTests(ApiFactory factory)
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

    private static async Task<string> Error(HttpResponseMessage res, HttpStatusCode expected)
    {
        res.StatusCode.Should().Be(expected, await res.Content.ReadAsStringAsync());
        return await res.Content.ReadAsStringAsync();
    }

    private static UpsertLeadRequest LeadReq(string company, string? status = null, DateOnly? followUp = null) =>
        new(company, "Ravi Kumar", "+91 98000 11111", "ravi@lead.test", "Pune", "Maharashtra", "Exhibition", "200 valves a month",
            followUp, status);

    private static async Task<ProductDto> Item(HttpClient c) =>
        await Ok<ProductDto>(await c.PostAsJsonAsync("/api/products",
            new UpsertProductRequest("EN-" + Guid.NewGuid().ToString("N")[..5], "Valve", null, 500m, 0, TaxRate: 18m)));

    private static async Task<List<ChecklistAnswerRequest>> AllYes(HttpClient c, string kind)
    {
        var questions = (await c.GetFromJsonAsync<List<ChecklistQuestionDto>>($"/api/checklists?kind={Uri.EscapeDataString(kind)}&activeOnly=true"))!;
        return questions.Select(q => new ChecklistAnswerRequest(q.Id, q.Question, "Yes", null)).ToList();
    }

    [Fact]
    public async Task A_lead_becomes_a_customer_whose_feasible_enquiry_is_quoted()
    {
        var c = await NewOrg();
        var item = await Item(c);
        var lead = await Ok<LeadDto>(await c.PostAsJsonAsync("/api/leads", LeadReq("Beta Pumps " + Guid.NewGuid().ToString("N")[..4])));
        lead.Number.Should().Be($"LD/001/{FinancialYear.Label(Today)}");
        lead.Status.Should().Be("New");

        var converted = await Ok<LeadDto>(await c.PostAsJsonAsync($"/api/leads/{lead.Id}/convert", new ConvertLeadRequest(null)));
        converted.Should().BeEquivalentTo(new { Status = "Converted", CustomerName = lead.CompanyName });
        var customer = (await c.GetFromJsonAsync<CustomerDto>($"/api/customers/{converted.CustomerId}"))!;
        customer.Should().BeEquivalentTo(new { ContactPerson = "Ravi Kumar", City = "Pune", State = "Maharashtra", Phone = "+91 98000 11111" });
        (await Error(await c.PutAsJsonAsync($"/api/leads/{lead.Id}", LeadReq("x")), HttpStatusCode.BadRequest)).Should().Contain("converted lead");

        // Enquiry: one master item, one not in the master yet.
        UpsertEnquiryRequest EnqReq(int qty) => new(customer.Id, lead.Id, null, "RFQ-77", Today.AddDays(30), null,
            [new EnquiryLineRequest(item.Id, null, qty, 450m), new EnquiryLineRequest(null, "Special flange, drg. F-12", 5)]);
        var enquiry = await Ok<EnquiryDto>(await c.PostAsJsonAsync("/api/enquiries", EnqReq(100)));
        enquiry.Should().BeEquivalentTo(new { Status = "Open", Feasibility = "Pending", LeadNumber = lead.Number, CustomerRef = "RFQ-77" });
        enquiry.Number.Should().Be($"EN/001/{FinancialYear.Label(Today)}");
        enquiry.Lines.Select(l => (l.Sku, l.Description, l.Quantity)).Should().Equal((item.Sku, null, 100), (null, "Special flange, drg. F-12", 5));

        // A quotation needs a feasible enquiry.
        var quote = new UpsertQuotationRequest(customer.Id, null, null, null, "30 days", null, null,
            [new QuotationLineRequest(item.Id, 100, 470m)], enquiry.Id);
        (await Error(await c.PostAsJsonAsync("/api/quotations", quote), HttpStatusCode.BadRequest)).Should().Contain("feasible");

        // Feasibility study against the standard checklist.
        var noAnswers = new FeasibilityRequest("Feasible", null, []);
        (await Error(await c.PutAsJsonAsync($"/api/enquiries/{enquiry.Id}/feasibility", noAnswers), HttpStatusCode.BadRequest))
            .Should().Contain("Answer at least one");
        await Ok<List<ChecklistQuestionDto>>(await c.PostAsJsonAsync("/api/checklists/standard", new AddStandardChecklistRequest(ChecklistKind.Feasibility)));
        var answers = await AllYes(c, ChecklistKind.Feasibility);
        answers.Should().HaveCount(7);
        var oneNo = answers.Select((a, i) => i == 0 ? a with { Answer = "No" } : a).ToList();
        (await Error(await c.PutAsJsonAsync($"/api/enquiries/{enquiry.Id}/feasibility", new FeasibilityRequest("Feasible", null, oneNo)),
            HttpStatusCode.BadRequest)).Should().Contain("needs a remark");
        (await Error(await c.PutAsJsonAsync($"/api/enquiries/{enquiry.Id}/feasibility", new FeasibilityRequest("Not Feasible", null, answers)),
            HttpStatusCode.BadRequest)).Should().Contain("why");
        var studied = await Ok<EnquiryDto>(await c.PutAsJsonAsync($"/api/enquiries/{enquiry.Id}/feasibility",
            new FeasibilityRequest("Feasible", "Flange via subcontract", answers)));
        studied.Should().BeEquivalentTo(new { Feasibility = "Feasible", FeasibilityBy = "Owner", FeasibilityRemarks = "Flange via subcontract" });
        studied.FeasibilityAnswers.Should().HaveCount(7).And.OnlyContain(a => a.Answer == "Yes");

        // Changing what is asked sends the study back to Pending.
        var changed = await Ok<EnquiryDto>(await c.PutAsJsonAsync($"/api/enquiries/{enquiry.Id}", EnqReq(120)));
        changed.Feasibility.Should().Be("Pending");
        await Ok<EnquiryDto>(await c.PutAsJsonAsync($"/api/enquiries/{enquiry.Id}/feasibility", new FeasibilityRequest("Feasible", null, answers)));

        var q = await Ok<QuotationDto>(await c.PostAsJsonAsync("/api/quotations", quote));
        q.Should().BeEquivalentTo(new { EnquiryId = enquiry.Id, EnquiryNumber = enquiry.Number, EnquiryRef = "RFQ-77" });
        var quoted = (await c.GetFromJsonAsync<EnquiryDto>($"/api/enquiries/{enquiry.Id}"))!;
        quoted.Status.Should().Be("Quoted");
        quoted.Quotations.Should().ContainSingle(x => x.Id == q.Id);
        (await Error(await c.PutAsJsonAsync($"/api/enquiries/{enquiry.Id}", EnqReq(5)), HttpStatusCode.BadRequest)).Should().Contain("quoted enquiry");
        (await Error(await c.PostAsJsonAsync("/api/quotations", quote), HttpStatusCode.BadRequest)).Should().Contain("already quoted");
        (await c.GetFromJsonAsync<LeadDto>($"/api/leads/{lead.Id}"))!.Enquiries.Should().ContainSingle(e => e.Id == enquiry.Id);

        // Deleting the (unauthorized) quotation re-opens the enquiry; the study stays.
        (await c.DeleteAsync($"/api/quotations/{q.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await c.GetFromJsonAsync<EnquiryDto>($"/api/enquiries/{enquiry.Id}"))!.Should()
            .BeEquivalentTo(new { Status = "Open", Feasibility = "Feasible" });

        // A customer with an enquiry can't be deleted; nor an item on one.
        (await c.DeleteAsync($"/api/customers/{customer.Id}")).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await c.DeleteAsync($"/api/products/{item.Id}")).IsSuccessStatusCode.Should().BeFalse();

        // Regret: closed, read-only.
        var regretted = await Ok<EnquiryDto>(await c.PostAsJsonAsync($"/api/enquiries/{enquiry.Id}/regret", new ReasonRequest("Capacity full until March")));
        regretted.Should().BeEquivalentTo(new { Status = "Regretted", RegretReason = "Capacity full until March" });
        (await Error(await c.PutAsJsonAsync($"/api/enquiries/{enquiry.Id}/feasibility", new FeasibilityRequest("Feasible", null, answers)),
            HttpStatusCode.BadRequest)).Should().Contain("regretted");
    }

    [Fact]
    public async Task Leads_follow_ups_lost_and_linking_an_existing_customer()
    {
        var c = await NewOrg();
        var name = "Gamma " + Guid.NewGuid().ToString("N")[..4];
        var due = await Ok<LeadDto>(await c.PostAsJsonAsync("/api/leads", LeadReq(name, "Contacted", Today)));
        var later = await Ok<LeadDto>(await c.PostAsJsonAsync("/api/leads", LeadReq(name + " 2", null, Today.AddDays(5))));
        (await Error(await c.PostAsJsonAsync("/api/leads", LeadReq("x", "Converted")), HttpStatusCode.BadRequest)).Should().Contain("Convert");

        var dueList = (await c.GetFromJsonAsync<PagedResult<LeadSummaryDto>>("/api/leads?followUpDue=true"))!.Items;
        dueList.Should().ContainSingle().Which.Should().Match<LeadSummaryDto>(l => l.Id == due.Id && l.FollowUpDue && l.Status == "Contacted");
        (await c.GetFromJsonAsync<PagedResult<LeadSummaryDto>>($"/api/leads?search={Uri.EscapeDataString(name)}"))!.Total.Should().Be(2);

        var lost = await Ok<LeadDto>(await c.PostAsJsonAsync($"/api/leads/{due.Id}/lost", new ReasonRequest("Bought from a competitor")));
        lost.Should().BeEquivalentTo(new { Status = "Lost", LostReason = "Bought from a competitor" });
        (await c.GetFromJsonAsync<PagedResult<LeadSummaryDto>>("/api/leads?followUpDue=true"))!.Items.Should().BeEmpty();
        (await Error(await c.PostAsJsonAsync($"/api/leads/{due.Id}/convert", new ConvertLeadRequest(null)), HttpStatusCode.BadRequest))
            .Should().Contain("lost lead");
        (await c.DeleteAsync($"/api/leads/{due.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Same name as an existing customer: link instead of creating a duplicate.
        var existing = await Ok<CustomerDto>(await c.PostAsJsonAsync("/api/customers", new UpsertCustomerRequest(name + " 2", null, null, null)));
        (await Error(await c.PostAsJsonAsync($"/api/leads/{later.Id}/convert", new ConvertLeadRequest(null)), HttpStatusCode.BadRequest))
            .Should().Contain("already exists");
        var linked = await Ok<LeadDto>(await c.PostAsJsonAsync($"/api/leads/{later.Id}/convert", new ConvertLeadRequest(existing.Id)));
        linked.Should().BeEquivalentTo(new { Status = "Converted", CustomerId = (Guid?)existing.Id });
        (await Error(await c.DeleteAsync($"/api/leads/{later.Id}"), HttpStatusCode.BadRequest)).Should().Contain("converted lead");

        // An enquiry may only name a lead converted to that customer.
        var other = await Ok<CustomerDto>(await c.PostAsJsonAsync("/api/customers", new UpsertCustomerRequest("Delta " + Guid.NewGuid().ToString("N")[..4], null, null, null)));
        (await Error(await c.PostAsJsonAsync("/api/enquiries", new UpsertEnquiryRequest(other.Id, later.Id, null, null, null, null,
            [new EnquiryLineRequest(null, "Bracket", 10)])), HttpStatusCode.BadRequest)).Should().Contain("isn't converted to this customer");
        (await Error(await c.PostAsJsonAsync("/api/enquiries", new UpsertEnquiryRequest(other.Id, null, null, null, null, null,
            [new EnquiryLineRequest(null, null, 10)])), HttpStatusCode.BadRequest)).Should().Contain("describe it");
    }

    [Fact]
    public async Task Checklists_rights_and_tenancy()
    {
        var c = await NewOrg();
        var std = await Ok<List<ChecklistQuestionDto>>(await c.PostAsJsonAsync("/api/checklists/standard",
            new AddStandardChecklistRequest(ChecklistKind.ContractReview)));
        std.Should().NotBeEmpty().And.OnlyContain(q => q.Kind == "Contract Review" && q.IsActive);
        (await Error(await c.PostAsJsonAsync("/api/checklists/standard", new AddStandardChecklistRequest(ChecklistKind.ContractReview)),
            HttpStatusCode.BadRequest)).Should().Contain("already has questions");
        (await Error(await c.PostAsJsonAsync("/api/checklists", new UpsertChecklistQuestionRequest("Other", "x")), HttpStatusCode.BadRequest))
            .Should().Contain("Unknown checklist");
        var added = await Ok<ChecklistQuestionDto>(await c.PostAsJsonAsync("/api/checklists",
            new UpsertChecklistQuestionRequest(ChecklistKind.RiskAnalysis, "Currency risk", 10)));
        var off = await Ok<ChecklistQuestionDto>(await c.PutAsJsonAsync($"/api/checklists/{added.Id}",
            new UpsertChecklistQuestionRequest(ChecklistKind.RiskAnalysis, "Currency risk (exports)", 10, IsActive: false)));
        off.Should().BeEquivalentTo(new { Question = "Currency risk (exports)", IsActive = false });
        (await c.GetFromJsonAsync<List<ChecklistQuestionDto>>("/api/checklists?kind=Risk%20Analysis&activeOnly=true"))!.Should().BeEmpty();

        // User: reads checklists, works leads and enquiries, can't change the master or delete.
        var user = await NewUserIn(c, "User");
        (await user.GetAsync("/api/checklists")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await user.PostAsJsonAsync("/api/checklists", new UpsertChecklistQuestionRequest(ChecklistKind.Feasibility, "x")))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var mine = await Ok<LeadDto>(await user.PostAsJsonAsync("/api/leads", LeadReq("Epsilon " + Guid.NewGuid().ToString("N")[..4])));
        (await user.DeleteAsync($"/api/leads/{mine.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Another organization sees none of it.
        var other = await NewOrg();
        (await other.GetAsync($"/api/leads/{mine.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.GetFromJsonAsync<PagedResult<LeadSummaryDto>>("/api/leads"))!.Items.Should().BeEmpty();
        (await other.GetFromJsonAsync<List<ChecklistQuestionDto>>("/api/checklists"))!.Should().BeEmpty();
        (await other.PutAsJsonAsync($"/api/checklists/{added.Id}", new UpsertChecklistQuestionRequest(ChecklistKind.RiskAnalysis, "x")))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_confirmed_po_gets_a_contract_review_then_a_risk_analysis()
    {
        var c = await NewOrg();
        var item = await Item(c);
        var cust = await Ok<CustomerDto>(await c.PostAsJsonAsync("/api/customers",
            new UpsertCustomerRequest("Gamma " + Guid.NewGuid().ToString("N")[..4], null, null, null)));
        var po = await Ok<CustomerPoDto>(await c.PostAsJsonAsync("/api/customer-pos", new UpsertCustomerPoRequest(cust.Id,
            "PO-" + Guid.NewGuid().ToString("N")[..6], null, null, null, [new CustomerPoLineRequest(item.Id, 10, 500m)])));
        po.ContractReview.Should().BeNull();
        await Ok<List<ChecklistQuestionDto>>(await c.PostAsJsonAsync("/api/checklists/standard", new AddStandardChecklistRequest(ChecklistKind.ContractReview)));
        await Ok<List<ChecklistQuestionDto>>(await c.PostAsJsonAsync("/api/checklists/standard", new AddStandardChecklistRequest(ChecklistKind.RiskAnalysis)));
        var review = await AllYes(c, ChecklistKind.ContractReview);
        var risk = await AllYes(c, ChecklistKind.RiskAnalysis);
        string Review(Guid id) => $"/api/customer-pos/{id}/contract-review";
        string Risk(Guid id) => $"/api/customer-pos/{id}/risk-analysis";

        // Only after the P.O. is authorized (= confirmed).
        (await Error(await c.PutAsJsonAsync(Review(po.Id), new ChecklistResultRequest("Accepted", null, review)), HttpStatusCode.BadRequest))
            .Should().Contain("Authorize the P.O.");
        await Ok<ApprovalResultDto>(await c.PostAsync($"/api/approvals/customer-po/{po.Id}/approve", null));

        // Risk analysis needs an accepting contract review first.
        (await Error(await c.PutAsJsonAsync(Risk(po.Id), new ChecklistResultRequest("Low", null, risk)), HttpStatusCode.BadRequest))
            .Should().Contain("contract review first");
        (await Error(await c.PutAsJsonAsync(Review(po.Id), new ChecklistResultRequest("Maybe", null, review)), HttpStatusCode.BadRequest))
            .Should().Contain("must be Accepted");
        (await Error(await c.PutAsJsonAsync(Review(po.Id), new ChecklistResultRequest("Accepted with Deviations", null, review)),
            HttpStatusCode.BadRequest)).Should().Contain("deviations");
        var reviewed = await Ok<CustomerPoDto>(await c.PutAsJsonAsync(Review(po.Id),
            new ChecklistResultRequest("Accepted with Deviations", "Delivery in two lots agreed", review)));
        reviewed.ContractReview.Should().BeEquivalentTo(new { Result = "Accepted with Deviations", Remarks = "Delivery in two lots agreed", By = "Owner" });
        reviewed.ContractReview!.Answers.Should().HaveCount(review.Count).And.OnlyContain(a => a.Answer == "Yes");

        (await Error(await c.PutAsJsonAsync(Risk(po.Id), new ChecklistResultRequest("High", null, risk)), HttpStatusCode.BadRequest))
            .Should().Contain("high risk");
        var analysed = await Ok<CustomerPoDto>(await c.PutAsJsonAsync(Risk(po.Id), new ChecklistResultRequest("High", "Second vendor for castings", risk)));
        analysed.RiskAnalysis.Should().BeEquivalentTo(new { Result = "High", Remarks = "Second vendor for castings", By = "Owner" });
        analysed.ContractReview!.Result.Should().Be("Accepted with Deviations");
        var listed = (await c.GetFromJsonAsync<PagedResult<CustomerPoSummaryDto>>($"/api/customer-pos?search={po.Number}"))!.Items.Single();
        listed.Should().BeEquivalentTo(new { ContractReview = "Accepted with Deviations", RiskLevel = "High" });

        // Reviewing again as Not Accepted clears the risk analysis (it was made for an accepted order).
        var rejected = await Ok<CustomerPoDto>(await c.PutAsJsonAsync(Review(po.Id), new ChecklistResultRequest("Not Accepted", "Tolerance not achievable", review)));
        rejected.ContractReview!.Result.Should().Be("Not Accepted");
        rejected.RiskAnalysis.Should().BeNull();
        (await Error(await c.PutAsJsonAsync(Risk(po.Id), new ChecklistResultRequest("Low", null, risk)), HttpStatusCode.BadRequest))
            .Should().Contain("did not accept");

        // A User (customer P.O. VRWU) may record it; a cancelled P.O. can't be reviewed.
        var user = await NewUserIn(c, "User");
        (await user.PutAsJsonAsync(Review(po.Id), new ChecklistResultRequest("Accepted", null, review))).StatusCode.Should().Be(HttpStatusCode.OK);
        await Ok<CustomerPoDto>(await c.PostAsync($"/api/customer-pos/{po.Id}/cancel", null));
        (await Error(await c.PutAsJsonAsync(Review(po.Id), new ChecklistResultRequest("Accepted", null, review)), HttpStatusCode.BadRequest))
            .Should().Contain("cancelled P.O.");

        // Other organizations don't see it.
        var other = await NewOrg();
        (await other.PutAsJsonAsync(Review(po.Id), new ChecklistResultRequest("Accepted", null, review))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
