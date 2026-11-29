using Erp.Api.Contracts;
using Erp.Api.Domain;
using Erp.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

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
        if (BearerToken() is not { } token) return Unauthorized();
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
        if (BearerToken() is not { } token) return Unauthorized();
        try
        {
            return await ai.ListProvidersAsync(token, ct);
        }
        catch (AiServiceException e)
        {
            return Problem(title: e.Message, statusCode: e.Status);
        }
    }

    /// <summary>Authentication already validated this bearer token (signature + active session).</summary>
    private string? BearerToken()
    {
        var header = Request.Headers[HeaderNames.Authorization].ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : null;
    }
}
