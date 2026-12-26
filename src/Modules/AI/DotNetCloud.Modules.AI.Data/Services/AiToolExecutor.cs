using System.Text.Json;
using DotNetCloud.Core.AI;
using DotNetCloud.Modules.AI.Services;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Modules.AI.Data.Services;

/// <summary>
/// Default <see cref="IAiToolExecutor"/>: caps the schema surface and truncates oversized
/// tool results at the source before they enter the model context.
/// </summary>
public sealed class AiToolExecutor : IAiToolExecutor
{
    private readonly IReadOnlyList<IAiTool> _tools;
    private readonly IAiSettingsProvider _settingsProvider;
    private readonly ILogger<AiToolExecutor> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="AiToolExecutor"/> class.
    /// </summary>
    public AiToolExecutor(
        IEnumerable<IAiTool> tools,
        IAiSettingsProvider settingsProvider,
        ILogger<AiToolExecutor> logger)
    {
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(settingsProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _tools = tools.ToList();
        _settingsProvider = settingsProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public IReadOnlyList<LlmToolDefinition> GetToolDefinitions(AiToolExecutionContext? context = null)
    {
        var definitions = new List<LlmToolDefinition>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var usedTokens = 0;

        foreach (var tool in _tools)
        {
            if (context is not null && !tool.IsAvailable(context))
            {
                continue;
            }

            var definition = tool.Definition;
            if (!names.Add(definition.Name))
            {
                _logger.LogWarning("Skipping duplicate AI tool definition {ToolName}", definition.Name);
                continue;
            }

            if (definitions.Count >= AiToolDefaults.MaxSchemaTools)
            {
                _logger.LogWarning(
                    "AI tool schema surface capped at {MaxTools} tools; skipping {ToolName}",
                    AiToolDefaults.MaxSchemaTools, definition.Name);
                continue;
            }

            var tokens = EstimateDefinitionTokens(definition);
            if (usedTokens + tokens > AiToolDefaults.MaxSchemaTokens)
            {
                _logger.LogWarning(
                    "AI tool schema surface exceeds {MaxTokens} estimated tokens; skipping {ToolName}",
                    AiToolDefaults.MaxSchemaTokens, definition.Name);
                continue;
            }

            definitions.Add(definition);
            usedTokens += tokens;
        }

        return definitions;
    }

    /// <inheritdoc />
    public async Task<AiToolExecutionResult> ExecuteAsync(
        LlmToolCall call,
        AiToolExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(context);

        var tool = _tools.FirstOrDefault(t => string.Equals(
            t.Definition.Name, call.Name, StringComparison.Ordinal));

        if (tool is null || !tool.IsAvailable(context))
        {
            return CreateError(call, $"Unknown or unavailable tool '{call.Name}'.");
        }

        JsonElement arguments;
        try
        {
            var argumentsJson = string.IsNullOrWhiteSpace(call.ArgumentsJson)
                ? "{}"
                : call.ArgumentsJson;
            using var document = JsonDocument.Parse(argumentsJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return CreateError(call, "Tool arguments must be a JSON object.");
            }

            arguments = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return CreateError(call, "Tool arguments must be valid JSON.");
        }

        var invocationContext = context with { ToolCallId = call.Id };
        AiToolResult result;
        try
        {
            result = await tool.ExecuteAsync(invocationContext, arguments, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AI tool {ToolName} failed for conversation {ConversationId}",
                call.Name, context.ConversationId);
            return CreateError(call, "The tool could not complete the request.");
        }

        if (result is null)
        {
            return CreateError(call, "The tool returned no result.");
        }

        var budget = await _settingsProvider.GetToolResultMaxTokensAsync(cancellationToken);
        if (budget <= 0)
        {
            budget = AiContextDefaults.ToolResultMaxTokens;
        }

        return ApplyResultCap(call, result, budget);
    }

    private static AiToolExecutionResult ApplyResultCap(LlmToolCall call, AiToolResult result, int budget)
    {
        var originalTokens = AiTokenEstimator.EstimateTokens(result.Content);
        if (originalTokens <= budget)
        {
            return new AiToolExecutionResult
            {
                CallId = call.Id,
                ToolName = call.Name,
                Content = result.Content,
                IsError = result.IsError,
                ConsentRequired = result.ConsentRequired,
                RequiredScopes = result.RequiredScopes,
                Truncated = false,
                OriginalTokens = originalTokens,
                AdminConfirmationRequired = result.AdminConfirmationRequired,
                AdminConfirmationId = result.AdminConfirmationId,
                AdminOperation = result.AdminOperation,
                AdminOperationSummary = result.AdminOperationSummary,
                FileWriteConfirmationRequired = result.FileWriteConfirmationRequired,
                FileWriteConfirmationId = result.FileWriteConfirmationId,
                FileWriteAction = result.FileWriteAction,
                FileWriteFileName = result.FileWriteFileName,
                FileWriteSummary = result.FileWriteSummary
            };
        }

        var truncated = TruncateWithContinuation(result, budget, out _, out _);
        return new AiToolExecutionResult
        {
            CallId = call.Id,
            ToolName = call.Name,
            Content = truncated,
            IsError = result.IsError,
            ConsentRequired = result.ConsentRequired,
            RequiredScopes = result.RequiredScopes,
            Truncated = true,
            OriginalTokens = originalTokens,
            AdminConfirmationRequired = result.AdminConfirmationRequired,
            AdminConfirmationId = result.AdminConfirmationId,
            AdminOperation = result.AdminOperation,
            AdminOperationSummary = result.AdminOperationSummary,
            FileWriteConfirmationRequired = result.FileWriteConfirmationRequired,
            FileWriteConfirmationId = result.FileWriteConfirmationId,
            FileWriteAction = result.FileWriteAction,
            FileWriteFileName = result.FileWriteFileName,
            FileWriteSummary = result.FileWriteSummary
        };
    }

    private static string TruncateWithContinuation(
        AiToolResult result,
        int budget,
        out int keptChars,
        out int remainingTokens)
    {
        var content = result.Content;
        var originalTokens = AiTokenEstimator.EstimateTokens(content);
        var low = 0;
        var high = content.Length;
        var best = string.Empty;
        var bestChars = 0;
        var bestRemaining = originalTokens;

        while (low <= high)
        {
            var mid = low + ((high - low) / 2);
            var cut = mid;
            if (cut > 0 && cut < content.Length && char.IsLowSurrogate(content[cut]))
            {
                cut--;
            }

            var prefix = content[..cut].TrimEnd();
            var prefixTokens = AiTokenEstimator.EstimateTokens(prefix);
            var remaining = Math.Max(1, originalTokens - prefixTokens);
            var suffix = BuildTruncationSuffix(result, remaining, prefix.Length);
            var candidate = prefix + suffix;

            if (AiTokenEstimator.EstimateTokens(candidate) <= budget)
            {
                best = candidate;
                bestChars = prefix.Length;
                bestRemaining = remaining;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        if (best.Length == 0)
        {
            best = AiTokenEstimator.TruncateToTokenBudget(content, budget, "…");
            bestChars = Math.Max(0, best.Length - 1);
            bestRemaining = Math.Max(1, originalTokens - AiTokenEstimator.EstimateTokens(best));
        }

        keptChars = bestChars;
        remainingTokens = bestRemaining;
        return best;
    }

    private static string BuildTruncationSuffix(
        AiToolResult result,
        int remainingTokens,
        int keptChars)
    {
        // Close any wrapper (for example the untrusted-document envelope) before the notice so
        // the model never sees a malformed document.
        var close = result.WrapperSuffix;
        if (result.ContinueOffset is { } continueOffset)
        {
            // Wrapper framing is not payload: only the payload characters advance the offset.
            var consumed = Math.Max(0, keptChars - result.WrapperPrefixChars);
            var nextOffset = result.StartOffset is { } startOffset
                ? startOffset + consumed
                : continueOffset;
            return string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"{close}\n\n… truncated, {remainingTokens} tokens remaining; call again with {result.ContinueParameter}={nextOffset}.");
        }

        return string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{close}\n\n… truncated, {remainingTokens} tokens remaining; narrow the request.");
    }

    private static AiToolExecutionResult CreateError(LlmToolCall call, string message)
    {
        var content = message;
        return new AiToolExecutionResult
        {
            CallId = call.Id,
            ToolName = call.Name,
            Content = content,
            IsError = true,
            Truncated = false,
            OriginalTokens = AiTokenEstimator.EstimateTokens(content)
        };
    }

    private static int EstimateDefinitionTokens(LlmToolDefinition definition)
        => AiTokenEstimator.EstimateTokens(
            string.Concat(definition.Name, "\n", definition.Description, "\n", definition.ParametersJson));
}
