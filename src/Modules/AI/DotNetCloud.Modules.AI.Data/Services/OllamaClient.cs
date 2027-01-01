using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using DotNetCloud.Core.AI;
using DotNetCloud.Modules.AI.Services;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Modules.AI.Data.Services;

/// <summary>
/// HTTP client for communicating with an LLM provider (Ollama, OpenAI-compatible, etc.).
/// Wraps the REST API for chat completions, streaming, and model listing.
/// Reads the base URL dynamically from <see cref="IAiSettingsProvider"/> on each request
/// so that admin settings changes take effect without a restart.
/// </summary>
public sealed class OllamaClient : IOllamaClient
{
    private readonly HttpClient _httpClient;
    private readonly IAiSettingsProvider _settingsProvider;
    private readonly ILogger<OllamaClient> _logger;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>
    /// Initializes a new instance of the <see cref="OllamaClient"/> class.
    /// </summary>
    public OllamaClient(HttpClient httpClient, IAiSettingsProvider settingsProvider, ILogger<OllamaClient> logger)
    {
        _httpClient = httpClient;
        _settingsProvider = settingsProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = await CreateRequestAsync(HttpMethod.Get, string.Empty, null, cancellationToken);
            // Ollama exposes GET / (returns "Ollama is running"), not /health
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Ollama health check failed");
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<LlmResponse> ChatAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var ollamaRequest = BuildChatRequest(request, stream: false);

        _logger.LogDebug("Sending chat request to Ollama: model={Model}, messages={Count}",
            request.Model, request.Messages.Count);

        using var timeoutCts = await CreateTimeoutCtsAsync(cancellationToken);
        using var httpRequest = await CreateRequestAsync(
            HttpMethod.Post, "api/chat", JsonContent.Create(ollamaRequest, options: JsonOptions), timeoutCts.Token);
        using var response = await _httpClient.SendAsync(httpRequest, timeoutCts.Token);
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            if (IsContextLengthError(errorBody))
            {
                throw new AiContextLimitException("The prompt exceeds the model's context length.");
            }

            response.EnsureSuccessStatusCode();
        }

        var ollamaResponse = await response.Content.ReadFromJsonAsync<OllamaChatResponse>(JsonOptions, cancellationToken)
            ?? throw new InvalidOperationException("Ollama returned null response");

        if (string.Equals(ollamaResponse.DoneReason, "length", StringComparison.OrdinalIgnoreCase))
        {
            throw new AiContextLimitException("The model stopped because the context length was reached.");
        }

        return new LlmResponse
        {
            Model = ollamaResponse.Model ?? request.Model,
            Message = new LlmMessage("assistant", ollamaResponse.Message?.Content ?? string.Empty)
            {
                ToolCalls = ToToolCalls(ollamaResponse.Message?.ToolCalls),
            },
            Done = ollamaResponse.Done,
            TotalDurationNs = ollamaResponse.TotalDuration,
            PromptEvalCount = ollamaResponse.PromptEvalCount,
            EvalCount = ollamaResponse.EvalCount,
            ToolCalls = ToToolCalls(ollamaResponse.Message?.ToolCalls),
        };
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<LlmResponseChunk> ChatStreamingAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var ollamaRequest = BuildChatRequest(request, stream: true);

        _logger.LogDebug("Sending streaming chat request to Ollama: model={Model}, messages={Count}",
            request.Model, request.Messages.Count);

        using var timeoutCts = await CreateTimeoutCtsAsync(cancellationToken);
        var effectiveToken = timeoutCts.Token;
        using var httpRequest = await CreateRequestAsync(
            HttpMethod.Post, "api/chat", JsonContent.Create(ollamaRequest, options: JsonOptions), effectiveToken);

        using var response = await _httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, effectiveToken);
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            if (IsContextLengthError(errorBody))
            {
                throw new AiContextLimitException("The prompt exceeds the model's context length.");
            }

            response.EnsureSuccessStatusCode();
        }

        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream);

        string? line;
        while ((line = await reader.ReadLineAsync(cancellationToken)) is not null)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                yield break;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            OllamaChatResponse? chunk;
            try
            {
                chunk = JsonSerializer.Deserialize<OllamaChatResponse>(line, JsonOptions);
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(ex, "Failed to deserialize Ollama streaming chunk: {Line}", line);
                continue;
            }

            if (chunk is null)
            {
                continue;
            }

            yield return new LlmResponseChunk
            {
                Model = chunk.Model ?? request.Model,
                Content = chunk.Message?.Content ?? string.Empty,
                Thinking = chunk.Message?.Thinking ?? string.Empty,
                Done = chunk.Done,
                TotalDurationNs = chunk.Done ? chunk.TotalDuration : null,
                EvalCount = chunk.Done ? chunk.EvalCount : null,
                PromptEvalCount = chunk.Done ? chunk.PromptEvalCount : null,
                ToolCalls = ToToolCalls(chunk.Message?.ToolCalls),
            };
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<LlmModelInfo>> ListModelsAsync(CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Listing models from Ollama");

        using var timeoutCts = await CreateTimeoutCtsAsync(cancellationToken);
        using var request = await CreateRequestAsync(HttpMethod.Get, "api/tags", null, timeoutCts.Token);
        using var response = await _httpClient.SendAsync(request, timeoutCts.Token);
        response.EnsureSuccessStatusCode();

        var tagsResponse = await response.Content.ReadFromJsonAsync<OllamaTagsResponse>(JsonOptions, cancellationToken);

        if (tagsResponse?.Models is null)
        {
            return Array.Empty<LlmModelInfo>();
        }

        return tagsResponse.Models.Select(m => new LlmModelInfo
        {
            Id = m.Name ?? string.Empty,
            Name = m.Name ?? string.Empty,
            Provider = "ollama",
            SizeBytes = m.Size,
            ParameterSize = m.Details?.ParameterSize,
            ModifiedAt = m.ModifiedAt
        }).ToArray();
    }

    private static OllamaChatRequest BuildChatRequest(LlmRequest request, bool stream)
    {
        var messages = new List<OllamaChatMessage>();

        // Prepend system prompt if provided
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            messages.Add(new OllamaChatMessage { Role = "system", Content = request.SystemPrompt });
        }

        messages.AddRange(request.Messages.Select(m => new OllamaChatMessage
        {
            Role = m.Role,
            Content = m.Content,
            ToolCalls = m.ToolCalls is { Count: > 0 }
                ? m.ToolCalls.Select(c => new OllamaToolCall
                {
                    Id = c.Id,
                    Function = new OllamaToolCallFunction
                    {
                        Name = c.Name,
                        Arguments = ParseArgumentsElement(c.ArgumentsJson),
                    },
                }).ToList()
                : null,
            ToolCallId = m.ToolCallId,
            ToolName = m.ToolName,
        }));

        var chatRequest = new OllamaChatRequest
        {
            Model = request.Model,
            Messages = messages,
            Stream = stream,
            // Thinking is off by default (gemma4 enables it by default when omitted). The window
            // (`num_ctx`) is deliberately never sent: it is a runner property, not a request one.
            Think = request.Think ?? false
        };

        if (request.Tools is { Count: > 0 })
        {
            chatRequest.Tools = request.Tools.Select(tool => new OllamaTool
            {
                Type = "function",
                Function = new OllamaToolFunction
                {
                    Name = tool.Name,
                    Description = tool.Description,
                    Parameters = ParseArgumentsElement(tool.ParametersJsonSchema),
                },
            }).ToList();
        }

        if (request.Temperature.HasValue || request.MaxTokens.HasValue)
        {
            chatRequest.Options = new OllamaOptions
            {
                Temperature = request.Temperature,
                NumPredict = request.MaxTokens
            };
        }

        return chatRequest;
    }

    private static readonly JsonElement EmptyObjectElement = ParseArgumentsElement("{}");

    /// <summary>Parses a raw JSON fragment into an element the serializer can embed verbatim.</summary>
    private static JsonElement ParseArgumentsElement(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return EmptyObjectElement;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return EmptyObjectElement;
        }
    }

    /// <summary>
    /// Converts Ollama tool calls to the core DTOs. Ollama carries arguments as a JSON object while
    /// OpenAI-style providers use a JSON string, so the arguments are always re-serialized as text.
    /// </summary>
    private static IReadOnlyList<LlmToolCall>? ToToolCalls(List<OllamaToolCall>? calls)
    {
        if (calls is null || calls.Count == 0)
        {
            return null;
        }

        var result = new List<LlmToolCall>(calls.Count);
        foreach (var call in calls)
        {
            var name = call.Function?.Name;
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var arguments = call.Function!.Arguments.ValueKind == JsonValueKind.Undefined
                ? "{}"
                : call.Function.Arguments.GetRawText();

            result.Add(new LlmToolCall(
                string.IsNullOrWhiteSpace(call.Id) ? Guid.CreateVersion7().ToString("N") : call.Id,
                name,
                arguments));
        }

        return result.Count == 0 ? null : result;
    }

    private static bool IsContextLengthError(string body)
        => body.Contains("context length", StringComparison.OrdinalIgnoreCase)
            || body.Contains("context window", StringComparison.OrdinalIgnoreCase)
            || body.Contains("maximum context", StringComparison.OrdinalIgnoreCase);

    private async Task<Uri> GetBaseUrlAsync(CancellationToken cancellationToken)
    {
        var url = await _settingsProvider.GetApiBaseUrlAsync(cancellationToken);
        return new Uri(url.TrimEnd('/') + "/");
    }

    /// <summary>
    /// Builds a request against the configured base URL, preserving any path prefix
    /// (for example <c>https://host/ollama</c>), and attaches the configured API key.
    /// </summary>
    private async Task<HttpRequestMessage> CreateRequestAsync(
        HttpMethod method, string path, HttpContent? content, CancellationToken cancellationToken)
    {
        var baseUrl = await GetBaseUrlAsync(cancellationToken);
        var uri = new Uri(baseUrl.ToString().TrimEnd('/') + "/" + path.TrimStart('/'));
        var request = new HttpRequestMessage(method, uri) { Content = content };

        var apiKey = await _settingsProvider.GetApiKeyAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(apiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        return request;
    }

    private async Task<CancellationTokenSource> CreateTimeoutCtsAsync(CancellationToken cancellationToken)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var seconds = await _settingsProvider.GetRequestTimeoutSecondsAsync(cancellationToken);
        if (seconds > 0)
            cts.CancelAfter(TimeSpan.FromSeconds(seconds));

        return cts;
    }

    // --- Ollama API DTOs (internal) ---

    private sealed class OllamaChatRequest
    {
        public string Model { get; set; } = string.Empty;
        public List<OllamaChatMessage> Messages { get; set; } = [];
        public bool Stream { get; set; }
        public bool? Think { get; set; }
        public OllamaOptions? Options { get; set; }
        public List<OllamaTool>? Tools { get; set; }
    }

    private sealed class OllamaChatMessage
    {
        public string Role { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public string? Thinking { get; set; }
        public List<OllamaToolCall>? ToolCalls { get; set; }
        public string? ToolCallId { get; set; }
        public string? ToolName { get; set; }
    }

    private sealed class OllamaTool
    {
        public string Type { get; set; } = "function";
        public OllamaToolFunction Function { get; set; } = new();
    }

    private sealed class OllamaToolFunction
    {
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public JsonElement Parameters { get; set; }
    }

    private sealed class OllamaToolCall
    {
        public string? Id { get; set; }
        public OllamaToolCallFunction? Function { get; set; }
    }

    private sealed class OllamaToolCallFunction
    {
        public string? Name { get; set; }
        public JsonElement Arguments { get; set; }
    }

    private sealed class OllamaOptions
    {
        public double? Temperature { get; set; }
        public int? NumPredict { get; set; }
    }

    private sealed class OllamaChatResponse
    {
        public string? Model { get; set; }
        public OllamaChatMessage? Message { get; set; }
        public bool Done { get; set; }
        public long? TotalDuration { get; set; }
        public long? LoadDuration { get; set; }
        public int? PromptEvalCount { get; set; }
        public int? EvalCount { get; set; }
        public string? DoneReason { get; set; }
    }

    private sealed class OllamaTagsResponse
    {
        public List<OllamaModelInfo>? Models { get; set; }
    }

    private sealed class OllamaModelInfo
    {
        public string? Name { get; set; }
        public long? Size { get; set; }
        public DateTime? ModifiedAt { get; set; }
        public OllamaModelDetails? Details { get; set; }
    }

    private sealed class OllamaModelDetails
    {
        public string? ParameterSize { get; set; }
        public string? QuantizationLevel { get; set; }
        public string? Format { get; set; }
        public string? Family { get; set; }
    }
}
