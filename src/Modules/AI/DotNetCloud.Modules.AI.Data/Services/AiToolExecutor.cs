using System.Text.Json;
using DotNetCloud.Core;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Modules.AI.Services;
using Microsoft.Extensions.Logging;
using IAuditLogger = DotNetCloud.Core.Capabilities.IAuditLogger;
using AuditEntry = DotNetCloud.Core.Capabilities.AuditEntry;
using AuditAction = DotNetCloud.Core.Capabilities.AuditAction;

namespace DotNetCloud.Modules.AI.Data.Services;

/// <summary>
/// Validates and runs the tool calls requested by the model in one assistant message. Arguments
/// are checked against the tool's JSON schema before execution, every result is trimmed to the
/// configured per-tool token cap, and every call is audited.
/// </summary>
public sealed class AiToolExecutor : IAiToolExecutor
{
    /// <summary>
    /// Maximum number of tool calls executed from one assistant message. Each result can be up to
    /// <see cref="AiContextDefaults.ToolResultMaxTokens"/> tokens, so an uncapped batch would blow
    /// the context budget in a single iteration. Extra calls still get a tool message (an error),
    /// so every requested call is answered.
    /// </summary>
    public const int MaxCallsPerMessage = 8;

    private const string ModuleId = "dotnetcloud.ai";

    private readonly IAiToolRegistry _registry;
    private readonly IAiSettingsProvider _settingsProvider;
    private readonly IAuditLogger _auditLogger;
    private readonly ILogger<AiToolExecutor> _logger;

    /// <summary>Initializes a new instance of the <see cref="AiToolExecutor"/> class.</summary>
    /// <param name="registry">Tool registry (resolves available tools per request).</param>
    /// <param name="settingsProvider">Settings provider (result token cap).</param>
    /// <param name="auditLogger">Audit logger (one row per call).</param>
    /// <param name="logger">Logger.</param>
    public AiToolExecutor(
        IAiToolRegistry registry,
        IAiSettingsProvider settingsProvider,
        IAuditLogger auditLogger,
        ILogger<AiToolExecutor> logger)
    {
        _registry = registry;
        _settingsProvider = settingsProvider;
        _auditLogger = auditLogger;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<AiToolExecutionOutcome> ExecuteAsync(
        AiToolRequestContext context,
        IReadOnlyList<LlmToolCall> calls,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(calls);

        var maxTokens = await _settingsProvider.GetToolResultMaxTokensAsync(cancellationToken);
        if (maxTokens <= 0)
        {
            maxTokens = AiContextDefaults.ToolResultMaxTokens;
        }

        var messages = new List<LlmMessage>(calls.Count);
        var hadError = false;

        for (var index = 0; index < calls.Count; index++)
        {
            var call = calls[index];
            cancellationToken.ThrowIfCancellationRequested();

            var result = index < MaxCallsPerMessage
                ? await ExecuteOneAsync(context, call, cancellationToken)
                : AiToolResult.Error(
                    "TOO_MANY_TOOL_CALLS",
                    $"At most {MaxCallsPerMessage} tools may be called in one message; call the remaining tools in the next step.");
            hadError |= result.IsError;

            var content = result.Content;
            var tokens = AiTokenEstimator.EstimateTokens(content);
            if (tokens > maxTokens)
            {
                var remaining = Math.Max(1, tokens - maxTokens);
                var notice = $"\n… truncated, about {remaining} tokens remaining; call again with a narrower request or offset.";
                content = AiTokenEstimator.TruncateToTokenBudget(content, maxTokens, notice);
                result = result with { Content = content, Truncated = true };
            }

            messages.Add(new LlmMessage("tool", content)
            {
                ToolCallId = call.Id,
                ToolName = call.Name,
            });

            await AuditAsync(context, call, result, content, cancellationToken);
        }
        return new AiToolExecutionOutcome
        {
            Messages = messages,
            HadError = hadError,
        };
    }

    private async Task<AiToolResult> ExecuteOneAsync(
        AiToolRequestContext context,
        LlmToolCall call,
        CancellationToken cancellationToken)
    {
        var tool = await _registry.FindAsync(context, call.Name, cancellationToken);
        if (tool is null)
        {
            // Same answer for "unknown tool" and "not allowed for this request": the model is
            // never told which tools exist but are withheld.
            return AiToolResult.Error("UNKNOWN_TOOL", $"The tool '{call.Name}' is not available.");
        }

        if (!TryParseArguments(tool, call.ArgumentsJson, out var args, out var validationError))
        {
            return AiToolResult.Error("INVALID_ARGUMENTS", validationError!);
        }

        try
        {
            var result = await tool.ExecuteAsync(context.UserId, args, cancellationToken);
            return result ?? AiToolResult.Error("TOOL_FAILED", "The tool returned no result.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AI tool '{ToolName}' failed", LogSanitizer.Sanitize(call.Name));
            return AiToolResult.Error("TOOL_FAILED", "The tool failed to run.");
        }
    }

    /// <summary>
    /// Parses the call arguments and checks the JSON-schema basics: an arguments object, and every
    /// property listed in the schema's <c>required</c> array present.
    /// </summary>
    private static bool TryParseArguments(
        IAiTool tool,
        string argumentsJson,
        out JsonElement args,
        out string? error)
    {
        args = default;
        error = null;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
        }
        catch (JsonException)
        {
            error = "The arguments are not valid JSON.";
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "The arguments must be a JSON object.";
                return false;
            }

            // Clone so the element outlives the JsonDocument.
            args = root.Clone();
        }

        if (!TryGetRequiredProperties(tool.ParametersJsonSchema, out var required))
        {
            // A schema we cannot read is a server-side defect: fail closed.
            error = "The tool's parameter schema is invalid.";
            return false;
        }

        foreach (var name in required)
        {
            if (!args.TryGetProperty(name, out _))
            {
                error = $"The required argument '{name}' is missing.";
                return false;
            }
        }

        return true;
    }

    private static bool TryGetRequiredProperties(string schemaJson, out IReadOnlyList<string> required)
    {
        required = [];
        try
        {
            using var schemaDocument = JsonDocument.Parse(schemaJson);
            var root = schemaDocument.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (!root.TryGetProperty("required", out var requiredElement))
            {
                return true;
            }

            if (requiredElement.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var names = new List<string>();
            foreach (var item in requiredElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    return false;
                }

                names.Add(item.GetString()!);
            }

            required = names;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task AuditAsync(
        AiToolRequestContext context,
        LlmToolCall call,
        AiToolResult result,
        string content,
        CancellationToken cancellationToken)
    {
        try
        {
            var entityId = TryGetTargetEntityId(call) ?? (Guid.TryParse(call.Id, out var parsed) ? parsed : Guid.CreateVersion7());
            await _auditLogger.LogAsync(new AuditEntry
            {
                Caller = new CallerContext(context.UserId, Array.Empty<string>(), CallerType.User),
                ModuleId = ModuleId,
                Action = AuditAction.Read,
                EntityType = "AiToolCall",
                EntityId = entityId,
                Description = $"tool:{LogSanitizer.Sanitize(call.Name)}:{(result.IsError ? "error" : "ok")}:chars={content.Length}",
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to audit an AI tool call");
        }
    }

    /// <summary>
    /// When the call names a file (a <c>fileId</c> GUID argument), that node id is the audit row's
    /// entity id so the file access is traceable from the audit log.
    /// </summary>
    private static Guid? TryGetTargetEntityId(LlmToolCall call)
    {
        if (string.IsNullOrWhiteSpace(call.ArgumentsJson))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(call.ArgumentsJson);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("fileId", out var fileIdElement)
                && fileIdElement.ValueKind == JsonValueKind.String
                && Guid.TryParse(fileIdElement.GetString(), out var fileId)
                && fileId != Guid.Empty)
            {
                return fileId;
            }
        }
        catch (JsonException)
        {
            // Invalid arguments are handled by the caller; no entity id to record.
        }

        return null;
    }
}
