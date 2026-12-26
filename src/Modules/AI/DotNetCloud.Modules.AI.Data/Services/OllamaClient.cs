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

        if (string.Equals(ollamaResponse.DoneReason, "length", StringComparison.OrdinalIgnoreCase)
            && await IsContextWindowExhaustedAsync(
                ollamaResponse.PromptEvalCount, ollamaResponse.EvalCount, cancellationToken))
        {
            throw new AiContextLimitException("The model stopped because the context window was exhausted.");
        }

        var toolCalls = MapToolCalls(ollamaResponse.Message?.ToolCalls);
        return new LlmResponse
        {
            Model = ollamaResponse.Model ?? request.Model,
            Message = new LlmMessage("assistant", ollamaResponse.Message?.Content ?? string.Empty)
            {
                ToolCalls = toolCalls.Count > 0 ? toolCalls : null
            },
            Done = ollamaResponse.Done,
            TotalDurationNs = ollamaResponse.TotalDuration,
            PromptEvalCount = ollamaResponse.PromptEvalCount,
            EvalCount = ollamaResponse.EvalCount,
            DoneReason = ollamaResponse.DoneReason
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

        using var stream = await response.Content.ReadAsStreamAsync(effectiveToken);
        using var reader = new StreamReader(stream);

        string? line;
        while ((line = await reader.ReadLineAsync(effectiveToken)) is not null)
        {
            if (effectiveToken.IsCancellationRequested)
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
                // Never log the raw provider line: it can carry prompt or user content.
                _logger.LogWarning(
                    "Failed to deserialize an Ollama streaming chunk ({ChunkLength} chars, {ExceptionType})",
                    line.Length,
                    ex.GetType().Name);
                continue;
            }

            if (chunk is null)
            {
                continue;
            }

            // A "length" finish means the generation ran out of room. Only treat it as context
            // exhaustion when the prompt plus reply reached the configured window; otherwise the
            // reply simply hit the output cap (num_predict) and the answer is truncated, not the
            // history. The caller distinguishes the two when deciding to compact.
            if (chunk.Done
                && string.Equals(chunk.DoneReason, "length", StringComparison.OrdinalIgnoreCase)
                && await IsContextWindowExhaustedAsync(chunk.PromptEvalCount, chunk.EvalCount, cancellationToken))
            {
                throw new AiContextLimitException("The model stopped because the context window was exhausted.");
            }

            yield return new LlmResponseChunk
            {
                Model = chunk.Model ?? request.Model,
                Content = chunk.Message?.Content ?? string.Empty,
                Thinking = chunk.Message?.Thinking ?? string.Empty,
                ToolCalls = MapToolCalls(chunk.Message?.ToolCalls),
                Done = chunk.Done,
                DoneReason = chunk.DoneReason,
                TotalDurationNs = chunk.Done ? chunk.TotalDuration : null,
                EvalCount = chunk.Done ? chunk.EvalCount : null,
                PromptEvalCount = chunk.Done ? chunk.PromptEvalCount : null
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

        messages.AddRange(request.Messages.Select(ToOllamaMessage));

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
                Function = new OllamaFunctionDefinition
                {
                    Name = tool.Name,
                    Description = tool.Description,
                    Parameters = ParseJsonElement(tool.ParametersJson)
                }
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

    private static OllamaChatMessage ToOllamaMessage(LlmMessage message)
    {
        var mapped = new OllamaChatMessage
        {
            Role = message.Role,
            Content = message.Content
        };

        if (message.ToolCalls is { Count: > 0 })
        {
            mapped.ToolCalls = message.ToolCalls.Select(call => new OllamaToolCall
            {
                Function = new OllamaToolCallFunction
                {
                    Name = call.Name,
                    Arguments = ParseJsonElement(call.ArgumentsJson)
                }
            }).ToList();
        }

        if (!string.IsNullOrWhiteSpace(message.ToolName))
        {
            mapped.ToolName = message.ToolName;
        }

        return mapped;
    }

    private static IReadOnlyList<LlmToolCall> MapToolCalls(List<OllamaToolCall>? toolCalls)
    {
        if (toolCalls is not { Count: > 0 })
        {
            return [];
        }

        return toolCalls.Select(call => new LlmToolCall
        {
            Id = Guid.CreateVersion7().ToString("N"),
            Name = call.Function?.Name ?? string.Empty,
            ArgumentsJson = ArgumentsJsonFrom(call.Function?.Arguments)
        }).ToList();
    }

    private static string ArgumentsJsonFrom(JsonElement? arguments)
    {
        if (arguments is not { } element || element.ValueKind == JsonValueKind.Undefined)
        {
            return "{}";
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            var raw = element.GetString();
            return string.IsNullOrWhiteSpace(raw) ? "{}" : raw;
        }

        return element.GetRawText();
    }

    private static JsonElement? ParseJsonElement(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.String)
            {
                var inner = root.GetString();
                if (!string.IsNullOrWhiteSpace(inner))
                {
                    using var innerDocument = JsonDocument.Parse(inner);
                    return innerDocument.RootElement.Clone();
                }

                return null;
            }

            return root.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsContextLengthError(string body)
        => body.Contains("context length", StringComparison.OrdinalIgnoreCase)
            || body.Contains("context window", StringComparison.OrdinalIgnoreCase)
            || body.Contains("maximum context", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a <c>length</c> finish reason was caused by the context window filling up rather
    /// than by the requested output cap (<c>num_predict</c>). When the window or the token counts
    /// are unknown it returns <see langword="false"/>: treating an output-truncated reply as a
    /// prompt overflow would hard-drop conversation history for no reason.
    /// </summary>
    public static bool IsContextWindowExhausted(int? promptEvalCount, int? evalCount, int contextWindow)
    {
        if (contextWindow <= 0 || promptEvalCount is null)
        {
            return false;
        }

        var used = (long)promptEvalCount.Value + (evalCount ?? 0);
        return used >= contextWindow;
    }

    private async Task<bool> IsContextWindowExhaustedAsync(
        int? promptEvalCount,
        int? evalCount,
        CancellationToken cancellationToken)
    {
        if (promptEvalCount is null)
        {
            return false;
        }

        var contextWindow = await _settingsProvider.GetContextWindowTokensAsync(cancellationToken);
        return IsContextWindowExhausted(promptEvalCount, evalCount, contextWindow);
    }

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

    private sealed class OllamaTool
    {
        public string Type { get; set; } = "function";
        public OllamaFunctionDefinition Function { get; set; } = new();
    }

    private sealed class OllamaFunctionDefinition
    {
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public JsonElement? Parameters { get; set; }
    }

    private sealed class OllamaChatMessage
    {
        public string Role { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public string? Thinking { get; set; }
        public List<OllamaToolCall>? ToolCalls { get; set; }
        public string? ToolName { get; set; }
    }

    private sealed class OllamaToolCall
    {
        public OllamaToolCallFunction? Function { get; set; }
    }

    private sealed class OllamaToolCallFunction
    {
        public string? Name { get; set; }
        public JsonElement? Arguments { get; set; }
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
