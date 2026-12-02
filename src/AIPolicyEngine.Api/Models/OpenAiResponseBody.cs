using System.Text.Json;

namespace AIPolicyEngine.Api.Models;

/// <summary>
/// Represents the relevant fields from an Azure OpenAI response.
/// </summary>
public sealed class OpenAiResponseBody
{
    public string? Model { get; set; }
    public string? Object { get; set; }
    public UsageData? Usage { get; set; }
    /// <summary>Chat Completions output, captured (redacted) on gateway trace spans.</summary>
    public JsonElement? Choices { get; set; }
    /// <summary>Responses API output, captured (redacted) on gateway trace spans.</summary>
    public JsonElement? Output { get; set; }
}
