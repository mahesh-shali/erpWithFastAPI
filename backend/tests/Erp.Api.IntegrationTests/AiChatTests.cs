using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Erp.Api.Contracts;
using Erp.Api.Services;
using FluentAssertions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Api.IntegrationTests;

/// <summary>POST /api/ai/chat: auth + page right in the API, then the (faked) internal gRPC call to the AI service.</summary>
[Collection(ApiCollection.Name)]
public class AiChatTests(ApiFactory factory)
{
    private const string Pw = "Passw0rd!";

    private sealed class FakeGateway : IAiAssistantGateway
    {
        public string? Token;
        public string? Binding;
        public string? Question;
        public IReadOnlyList<AiChatTurn>? History;
        public string? Provider = "(not called)";
        public AiServiceException? Fail;

        public Task<AiChatAnswer> ChatAsync(
            CallerToken caller, string question, IReadOnlyList<AiChatTurn> history, string? provider, CancellationToken ct)
        {
            (Token, Binding, Question, History, Provider) = (caller.AccessToken, caller.Binding, question, history, provider);
            if (Fail is not null) throw Fail;
            using var rows = JsonDocument.Parse("""[[42, "2026-01-02", 12.5]]""");
            return Task.FromResult(new AiChatAnswer("You have 42 customers.", ["SELECT 1"], ["n", "day", "x"],
                rows.RootElement.Clone(), false, 31, provider ?? "groq", provider == "local" ? "qwen2.5:7b" : "openai/gpt-oss-120b"));
        }

        public Task<AiProvidersDto> ListProvidersAsync(CallerToken caller, CancellationToken ct)
        {
            (Token, Binding) = (caller.AccessToken, caller.Binding);
            if (Fail is not null) throw Fail;
            return Task.FromResult(new AiProvidersDto("groq", [
                new AiProviderDto("groq", "Groq (cloud)", "openai/gpt-oss-120b"),
                new AiProviderDto("local", "Local model", "qwen2.5:7b")]));
        }
    }

    private async Task<(HttpClient Client, string Token, FakeGateway Ai)> Owner()
    {
        var ai = new FakeGateway();
        var app = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IAiAssistantGateway>(ai)));
        var c = app.CreateClient();
        var res = await c.PostAsJsonAsync("/api/auth/register",
            new RegisterRequest("AI Org " + Guid.NewGuid().ToString("N")[..6], $"owner{Guid.NewGuid():N}@x.com", Pw, "Owner"));
        res.EnsureSuccessStatusCode();
        var auth = (await res.Content.ReadFromJsonAsync<AuthResponse>())!;
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return (c, auth.AccessToken!, ai);
    }

    [Fact]
    public async Task Forwards_the_callers_token_and_returns_the_rest_shape()
    {
        var (c, token, ai) = await Owner();

        var res = await c.PostAsJsonAsync("/api/ai/chat", new
        {
            question = "How many customers?",
            history = new[] { new { role = "user", content = "hi" }, new { role = "assistant", content = "hello" } },
        });

        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        ai.Token.Should().Be(token);
        ai.Question.Should().Be("How many customers?");
        ai.History.Should().Equal(new AiChatTurn("user", "hi"), new AiChatTurn("assistant", "hello"));

        var body = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
        body.GetProperty("answer").GetString().Should().Be("You have 42 customers.");
        body.GetProperty("sql")[0].GetString().Should().Be("SELECT 1");
        body.GetProperty("columns").GetArrayLength().Should().Be(3);
        body.GetProperty("rows").GetRawText().Should().Be("""[[42,"2026-01-02",12.5]]""");
        body.GetProperty("cached").GetBoolean().Should().BeFalse();
        body.GetProperty("latency_ms").GetInt32().Should().Be(31); // same key as the AI service's /ai/chat
        body.GetProperty("provider").GetString().Should().Be("groq");
        body.GetProperty("model").GetString().Should().Be("openai/gpt-oss-120b");
        ai.Provider.Should().BeNull(); // no choice = the AI service's default
    }

    [Fact]
    public async Task Forwards_the_chosen_llm_provider()
    {
        var (c, _, ai) = await Owner();

        var res = await c.PostAsJsonAsync("/api/ai/chat", new { question = "How many customers?", provider = "local" });

        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        ai.Provider.Should().Be("local");
        var body = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
        body.GetProperty("provider").GetString().Should().Be("local");
        body.GetProperty("model").GetString().Should().Be("qwen2.5:7b");
    }

    [Fact]
    public async Task Lists_the_llm_providers_with_the_callers_token()
    {
        var (c, token, ai) = await Owner();

        var res = await c.GetAsync("/api/ai/providers");

        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        ai.Token.Should().Be(token);
        var body = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
        body.GetProperty("default").GetString().Should().Be("groq");
        body.GetProperty("providers").EnumerateArray().Select(p => p.GetProperty("name").GetString())
            .Should().Equal("groq", "local");
        body.GetProperty("providers")[1].GetProperty("model").GetString().Should().Be("qwen2.5:7b");
    }

    [Fact]
    public async Task Providers_requires_authentication()
    {
        var (c, _, ai) = await Owner();
        c.DefaultRequestHeaders.Authorization = null;

        (await c.GetAsync("/api/ai/providers")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        ai.Token.Should().BeNull();
    }

    [Fact]
    public async Task Requires_authentication()
    {
        var (c, _, ai) = await Owner();
        c.DefaultRequestHeaders.Authorization = null;

        (await c.PostAsJsonAsync("/api/ai/chat", new { question = "hi" })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        ai.Question.Should().BeNull();
    }

    [Theory]
    [InlineData("""{"question":""}""")]
    [InlineData("""{"question":"ok","history":[{"role":"robot","content":"x"}]}""")]
    [InlineData("""{"question":"ok","provider":"Local; DROP"}""")]
    public async Task Invalid_input_is_rejected_before_calling_the_ai_service(string json)
    {
        var (c, _, ai) = await Owner();

        var res = await c.PostAsync("/api/ai/chat", new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

        res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        ai.Question.Should().BeNull();
    }

    [Fact]
    public async Task Ai_service_refusals_keep_their_status_and_message()
    {
        var (c, _, ai) = await Owner();
        ai.Fail = new AiServiceException(429, "Rate limit exceeded. Try again in a minute.");

        var res = await c.PostAsJsonAsync("/api/ai/chat", new { question = "hi" });

        res.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        var problem = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
        problem.GetProperty("title").GetString().Should().Be("Rate limit exceeded. Try again in a minute.");
    }

    /// <summary>Stands in for the AI service's REST /ai/chat: records the request, answers with a fixed body.</summary>
    private sealed class StubAiService : HttpMessageHandler
    {
        public Uri? Url;
        public string? Authorization;
        public string? Binding;
        public string? Body;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            (Url, Authorization) = (request.RequestUri, request.Headers.Authorization?.ToString());
            Binding = request.Headers.TryGetValues("x-token-binding", out var b) ? b.Single() : null;
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"answer":"Pune has the most.","sql":["SELECT city"],"columns":["city"],"rows":[["Pune"]],"cached":false,"latency_ms":9}""",
                    System.Text.Encoding.UTF8, "application/json"),
            };
        }
    }

    [Fact]
    public async Task The_web_apps_session_cookie_is_forwarded_as_the_callers_token()
    {
        var (c, _, ai) = await Owner();
        c.DefaultRequestHeaders.Authorization = null;
        c.DefaultRequestHeaders.Add("X-ERP-Client", "web");
        var refresh = await c.PostAsync("/api/auth/refresh", null);
        string Cookie(string name) => refresh.Headers.GetValues("Set-Cookie").Single(v => v.StartsWith(name + "="))
            .Split(';')[0][(name.Length + 1)..];

        (await c.PostAsJsonAsync("/api/ai/chat", new { question = "q" })).StatusCode.Should().Be(HttpStatusCode.OK);

        ai.Token.Should().Be(Cookie("erp_session"));
        ai.Binding.Should().Be(Cookie("erp_bind"));
    }

    [Fact]
    public async Task Http_transport_posts_to_the_ai_service_rest_endpoint_with_the_callers_token()
    {
        var stub = new StubAiService();
        using var app = factory.WithWebHostBuilder(b => b
            .UseSetting("AiService:Transport", "http")
            .UseSetting("AiService:BaseUrl", "https://ai.example.test")
            .ConfigureTestServices(s => s.AddHttpClient<IAiAssistantGateway, HttpAiAssistantGateway>()
                .ConfigurePrimaryHttpMessageHandler(() => stub)));
        var c = app.CreateClient();
        var reg = await c.PostAsJsonAsync("/api/auth/register",
            new RegisterRequest("AI Http " + Guid.NewGuid().ToString("N")[..6], $"owner{Guid.NewGuid():N}@x.com", Pw, "Owner"));
        reg.EnsureSuccessStatusCode();
        var token = (await reg.Content.ReadFromJsonAsync<AuthResponse>())!.AccessToken!;
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var res = await c.PostAsJsonAsync("/api/ai/chat", new { question = "Top city?" });

        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        stub.Url.Should().Be(new Uri("https://ai.example.test/ai/chat"));
        stub.Authorization.Should().Be($"Bearer {token}");
        reg.Headers.GetValues("Set-Cookie").Should().Contain(h => h.StartsWith($"erp_bind={stub.Binding};"));
        JsonDocument.Parse(stub.Body!).RootElement.GetProperty("question").GetString().Should().Be("Top city?");
        var body = JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
        body.GetProperty("answer").GetString().Should().Be("Pune has the most.");
        body.GetProperty("rows").GetRawText().Should().Be("""[["Pune"]]""");
        body.GetProperty("latency_ms").GetInt32().Should().Be(9);
    }

    [Fact]
    public void Unknown_transport_refuses_to_start()
    {
        using var app = factory.WithWebHostBuilder(b => b.UseSetting("AiService:Transport", "carrier-pigeon"));

        var act = () => app.CreateClient();

        act.Should().Throw<InvalidOperationException>().WithMessage("*AiService:Transport*");
    }
}
