using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Infrastructure;
using Erp.Api.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

/// <summary>
/// AI Assistant. The API authenticates the caller and checks the page right, then forwards the question to the
/// AI service over internal gRPC (IAiAssistantGateway) with the caller's own token, which the AI service
/// validates again before running SQL under RLS for that tenant.
/// </summary>
[ApiController]
[Route("api/ai")]
public class AiController(IAiAssistantGateway ai) : ControllerBase
{
    [HttpPost("chat"), RequirePage(PageKeys.AiChat)]
    public async Task<ActionResult<AiChatResponseDto>> Chat(AiChatRequestDto req, CancellationToken ct)
    {
        if (await CallerAsync() is not { } token) return Unauthorized();
        try
        {
            var history = (req.History ?? []).Select(t => new AiChatTurn(t.Role, t.Content)).ToList();
            var provider = string.IsNullOrEmpty(req.Provider) ? null : req.Provider;
            var a = await ai.ChatAsync(token, req.Question, history, provider, ct);
            return new AiChatResponseDto(a.Answer, a.Sql, a.Columns, a.Rows, a.Cached, a.LatencyMs, a.Provider, a.Model);
        }
        catch (AiServiceException e)
        {
            return Problem(title: e.Message, statusCode: e.Status);
        }
    }

    /// <summary>The LLMs the AI service can answer with (Groq in the cloud, a local model), for the chat's picker.</summary>
    [HttpGet("providers"), RequirePage(PageKeys.AiChat)]
    public async Task<ActionResult<AiProvidersDto>> Providers(CancellationToken ct)
    {
        if (await CallerAsync() is not { } token) return Unauthorized();
        try
        {
            return await ai.ListProvidersAsync(token, ct);
        }
        catch (AiServiceException e)
        {
            return Problem(title: e.Message, statusCode: e.Status);
        }
    }

    /// <summary>Authentication already validated this token (signature, binding cookie, active session).</summary>
    private async Task<CallerToken?> CallerAsync() =>
        await HttpContext.GetTokenAsync("access_token") is { Length: > 0 } token // from the header or the session cookie
            ? new CallerToken(token,
                User.HasClaim(c => c.Type == AuthClaims.Binding) ? Request.Cookies[TokenBinding.CookieName] : null)
            : null;
}
