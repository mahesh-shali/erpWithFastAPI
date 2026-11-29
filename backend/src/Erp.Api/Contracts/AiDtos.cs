using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Erp.Api.Contracts;

// POST /api/ai/chat. Same shape and limits as the AI service's REST /ai/chat, so clients can switch paths only.

public record AiChatTurnDto(
    [Required, RegularExpression("^(user|assistant)$")] string Role,
    [Required(AllowEmptyStrings = true), MaxLength(4000)] string Content);

/// <param name="Provider">The LLM to answer with ("groq", "local"); null/empty = the AI service's default.
/// Choices come from GET /api/ai/providers.</param>
public record AiChatRequestDto(
    [Required, StringLength(1000, MinimumLength = 1)] string Question,
    [MaxLength(10)] List<AiChatTurnDto>? History,
    [RegularExpression("^[a-z0-9_-]{0,32}$")] string? Provider = null);

/// <summary>Rows: the AI service's JSON passed through untouched. latency_ms stays snake_case like /ai/chat.</summary>
public record AiChatResponseDto(
    string Answer, IReadOnlyList<string> Sql, IReadOnlyList<string> Columns, JsonElement Rows, bool Cached,
    [property: JsonPropertyName("latency_ms")] int LatencyMs, string Provider, string Model);

/// <summary>GET /api/ai/providers: the LLMs the AI service can answer with (Groq, a local model).</summary>
public record AiProviderDto(string Name, string Label, string Model);
public record AiProvidersDto(string? Default, IReadOnlyList<AiProviderDto> Providers);
