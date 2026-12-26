using System.Text.Json;
using DotNetCloud.Core.AI;

namespace DotNetCloud.Modules.AI.Services;

/// <summary>
/// Serializes and deserializes <see cref="LlmToolCall"/> values stored on
/// <c>ConversationMessage.ToolCallsJson</c>.
/// </summary>
public static class AiToolCallSerialization
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>Serializes tool calls to the persisted JSON representation.</summary>
    public static string Serialize(IReadOnlyList<LlmToolCall> toolCalls)
    {
        ArgumentNullException.ThrowIfNull(toolCalls);
        return JsonSerializer.Serialize(toolCalls, Options);
    }

    /// <summary>Deserializes persisted tool calls, returning an empty list for missing or invalid JSON.</summary>
    public static IReadOnlyList<LlmToolCall> Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<LlmToolCall>>(json, Options) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
