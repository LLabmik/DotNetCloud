using System.Text.Json;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Grpc.Core;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Modules.AI.Data.Services.Tools;

/// <summary>Shared mode, role, budget and core-error handling for administration tools.</summary>
internal abstract class AiAdminToolBase : IAiTool
{
    private readonly IDncModuleApi _moduleApi;
    private readonly ILogger _logger;

    protected AiAdminToolBase(
        string operation,
        IDncModuleApi moduleApi,
        ILogger logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentNullException.ThrowIfNull(moduleApi);
        ArgumentNullException.ThrowIfNull(logger);

        Operation = operation;
        _moduleApi = moduleApi;
        _logger = logger;
        Definition = AiAdminToolDefinitions.GetDefinition(operation);
    }

    /// <summary>The allowlisted operation this tool maps to.</summary>
    public string Operation { get; }

    /// <inheritdoc />
    public LlmToolDefinition Definition { get; }

    /// <summary>The core module API used for read-only operations.</summary>
    protected IDncModuleApi ModuleApi => _moduleApi;

    /// <inheritdoc />
    public bool IsAvailable(AiToolExecutionContext context) =>
        context.Caller.Type == CallerType.User
        && context.Caller.UserId != Guid.Empty
        && string.Equals(
            ConversationModes.Normalize(context.Mode),
            ConversationModes.Admin,
            StringComparison.Ordinal)
        && context.IsAdministrator;

    /// <inheritdoc />
    public async Task<AiToolResult> ExecuteAsync(
        AiToolExecutionContext context,
        JsonElement arguments,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!IsAvailable(context))
        {
            return Error(AiAdminToolDefinitions.AdminRequiredMessage);
        }

        var budget = context.AdminBudget ?? new AiAdminOperationBudget();
        if (!budget.TryConsume())
        {
            return Error(AiAdminToolDefinitions.BudgetExceededMessage);
        }

        try
        {
            return await ExecuteCoreAsync(context, arguments, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "AI administration tool {ToolName} failed with {ExceptionType}",
                Definition.Name,
                ex.GetType().Name);
            return Error("The administration operation could not be completed.");
        }
    }

    /// <summary>Runs the tool-specific action.</summary>
    protected abstract Task<AiToolResult> ExecuteCoreAsync(
        AiToolExecutionContext context,
        JsonElement arguments,
        CancellationToken cancellationToken);

    /// <summary>Reads a required string argument.</summary>
    protected static bool TryReadRequiredString(
        JsonElement arguments,
        string propertyName,
        out string value)
    {
        value = string.Empty;
        if (arguments.ValueKind == JsonValueKind.Object
            && arguments.TryGetProperty(propertyName, out var property)
            && property.ValueKind == JsonValueKind.String)
        {
            var text = property.GetString();
            if (!string.IsNullOrWhiteSpace(text))
            {
                value = text.Trim();
                return true;
            }
        }

        return false;
    }

    /// <summary>Reads an optional integer argument.</summary>
    protected static bool TryReadOptionalInt(
        JsonElement arguments,
        string propertyName,
        out int? value,
        out bool invalid)
    {
        value = null;
        invalid = false;
        if (arguments.ValueKind != JsonValueKind.Object
            || !arguments.TryGetProperty(propertyName, out var property))
        {
            return true;
        }

        if (property.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out var parsed))
        {
            value = parsed;
            return true;
        }

        invalid = true;
        return false;
    }

    /// <summary>Reads an optional string argument.</summary>
    protected static bool TryReadOptionalString(
        JsonElement arguments,
        string propertyName,
        out string? value)
    {
        value = null;
        if (arguments.ValueKind != JsonValueKind.Object
            || !arguments.TryGetProperty(propertyName, out var property)
            || property.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (property.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var text = property.GetString();
        value = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        return true;
    }

    /// <summary>Invokes a core administration operation and maps its outcome.</summary>
    protected async Task<AiToolResult> InvokeCoreOperationAsync(
        AdminOperationRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await ModuleApi.ExecuteAdminOperationAsync(
                new DncAdminOperationRequest(
                    request.Operation,
                    request.ModuleId,
                    request.Lines,
                    request.Level,
                    request.ConversationId?.ToString()),
                cancellationToken);

            if (result.Succeeded)
            {
                return new AiToolResult
                {
                    Content = string.IsNullOrWhiteSpace(result.Output)
                        ? "The administration operation completed."
                        : result.Output
                };
            }

            return Error(result.Status switch
            {
                "Forbidden" => "Administrator role is required.",
                _ when !string.IsNullOrWhiteSpace(result.ErrorMessage) => result.ErrorMessage,
                _ => AiAdminToolDefinitions.OperationRefusedMessage
            });
        }
        catch (DncModuleApiException ex)
        {
            return Error(ex.Code switch
            {
                "CAP_NOT_GRANTED" or "CAP_FORBIDDEN" => AiAdminToolDefinitions.CapabilityNotGrantedMessage,
                "PERMISSION_DENIED" or "AUTH_REQUIRED" => "Administrator role is required.",
                _ => "The administration operation could not be completed."
            });
        }
        catch (RpcException ex)
        {
            return Error(ex.StatusCode switch
            {
                StatusCode.PermissionDenied => "Administrator role is required.",
                StatusCode.Unauthenticated => "Administrator role is required.",
                _ => "The administration operation could not be completed."
            });
        }
    }

    /// <summary>Creates an error result.</summary>
    protected static AiToolResult Error(string message) => new()
    {
        Content = message,
        IsError = true
    };
}

/// <summary>Read-only administration tool that calls the core capability directly.</summary>
internal sealed class AiAdminReadTool : AiAdminToolBase
{
    public AiAdminReadTool(
        string operation,
        IDncModuleApi moduleApi,
        ILogger<AiAdminReadTool> logger)
        : base(operation, moduleApi, logger)
    {
    }

    /// <inheritdoc />
    protected override Task<AiToolResult> ExecuteCoreAsync(
        AiToolExecutionContext context,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        string? moduleId = null;
        if (AiAdminDefinitions.RequiresModuleId(Operation))
        {
            if (!TryReadRequiredString(arguments, "moduleId", out moduleId))
            {
                return Task.FromResult(Error("A moduleId argument is required."));
            }
        }

        int? lines = null;
        if (Operation == AdminOperationNames.LogsTail)
        {
            if (!TryReadOptionalInt(arguments, "lines", out lines, out var invalid) || invalid)
            {
                return Task.FromResult(Error("lines must be an integer between 1 and 500."));
            }
        }

        string? level = null;
        if (Operation == AdminOperationNames.LogsTail
            && !TryReadOptionalString(arguments, "level", out level))
        {
            return Task.FromResult(Error("level must be a string."));
        }

        return InvokeCoreOperationAsync(
            new AdminOperationRequest
            {
                Operation = Operation,
                ModuleId = moduleId,
                Lines = lines,
                Level = level,
                ConversationId = context.ConversationId
            },
            cancellationToken);
    }
}

/// <summary>Mutating administration tool that only proposes the operation for confirmation.</summary>
internal sealed class AiAdminMutatingTool : AiAdminToolBase
{
    private readonly IAiAdminConfirmationService _confirmations;

    public AiAdminMutatingTool(
        string operation,
        IDncModuleApi moduleApi,
        IAiAdminConfirmationService confirmations,
        ILogger<AiAdminMutatingTool> logger)
        : base(operation, moduleApi, logger)
    {
        ArgumentNullException.ThrowIfNull(confirmations);
        _confirmations = confirmations;
    }

    /// <inheritdoc />
    protected override async Task<AiToolResult> ExecuteCoreAsync(
        AiToolExecutionContext context,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        if (!TryReadRequiredString(arguments, "moduleId", out var moduleId))
        {
            return Error("A moduleId argument is required.");
        }

        var request = new AdminOperationRequest
        {
            Operation = Operation,
            ModuleId = moduleId,
            ConversationId = context.ConversationId
        };
        var summary = AiAdminToolDefinitions.Describe(Operation, moduleId);
        var toolCallId = string.IsNullOrWhiteSpace(context.ToolCallId)
            ? Guid.CreateVersion7().ToString("N")
            : context.ToolCallId;

        var proposal = await _confirmations.ProposeAsync(
            context.ConversationId,
            context.Caller.UserId,
            toolCallId,
            request,
            summary,
            cancellationToken);

        return new AiToolResult
        {
            Content = AiAdminToolDefinitions.ConfirmationRequiredMessage,
            AdminConfirmationRequired = true,
            AdminConfirmationId = proposal.ToolCallId,
            AdminOperation = proposal.Operation,
            AdminOperationSummary = proposal.Summary
        };
    }
}

/// <summary>Operation metadata helpers shared by admin tools.</summary>
internal static class AiAdminDefinitions
{
    /// <summary>Whether an operation needs a module id.</summary>
    public static bool RequiresModuleId(string operation) =>
        operation is AdminOperationNames.ModuleInfo
            or AdminOperationNames.ModuleVerify
            or AdminOperationNames.ModuleStart
            or AdminOperationNames.ModuleStop
            or AdminOperationNames.ModuleRestart
            or AdminOperationNames.ModuleRollback;
}
