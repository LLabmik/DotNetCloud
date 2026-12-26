using System.Text.Json;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Errors;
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
        LlmToolDefinition definition,
        IDncModuleApi moduleApi,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(moduleApi);
        ArgumentNullException.ThrowIfNull(logger);

        _moduleApi = moduleApi;
        _logger = logger;
        Definition = definition;
    }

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

    /// <summary>
    /// Consumes one administration-operation slot for the current user message. It is called only
    /// after the arguments validate, so a malformed call never uses up the budget.
    /// </summary>
    /// <param name="context">The tool context carrying the per-message budget.</param>
    /// <returns><see langword="null"/> when a slot was available; otherwise the refusal result.</returns>
    protected static AiToolResult? TryConsumeBudget(AiToolExecutionContext context)
    {
        var budget = context.AdminBudget ?? new AiAdminOperationBudget();
        return budget.TryConsume() ? null : Error(AiAdminToolDefinitions.BudgetExceededMessage);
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
                    request.ConversationId?.ToString(),
                    request.Component),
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
            if (IsCapabilityNotGranted(ex))
            {
                return Error(AiAdminToolDefinitions.CapabilityNotGrantedMessage);
            }

            return Error(ex.StatusCode switch
            {
                StatusCode.PermissionDenied or StatusCode.Unauthenticated => "Administrator role is required.",
                _ => "The administration operation could not be completed."
            });
        }
    }

    /// <summary>
    /// Whether the core refused the RPC because the module lacks the <c>IAdminOperations</c>
    /// capability (rather than because the acting user is not an administrator).
    /// </summary>
    /// <param name="exception">The refused RPC.</param>
    /// <returns><see langword="true"/> when the capability is not granted.</returns>
    private static bool IsCapabilityNotGranted(RpcException exception)
        => exception.StatusCode == StatusCode.PermissionDenied
            && (string.Equals(
                    exception.Trailers?.GetValue("error-code"),
                    ErrorCodes.CapabilityNotGranted,
                    StringComparison.Ordinal)
                || (exception.Status.Detail?.Contains(
                    ErrorCodes.CapabilityNotGranted,
                    StringComparison.Ordinal) ?? false));

    /// <summary>Creates an error result.</summary>
    protected static AiToolResult Error(string message) => new()
    {
        Content = message,
        IsError = true
    };
}

/// <summary>
/// Grouped administration tool: resolves the requested operation from the operation catalogue
/// (never a second list), validates its typed arguments, and either runs it (read-only) or
/// proposes it for user confirmation (mutating).
/// </summary>
internal abstract class AiAdminGroupToolBase : AiAdminToolBase
{
    private readonly IAiAdminConfirmationService? _confirmations;

    protected AiAdminGroupToolBase(
        LlmToolDefinition definition,
        IDncModuleApi moduleApi,
        IAiAdminConfirmationService? confirmations,
        ILogger logger)
        : base(definition, moduleApi, logger)
    {
        _confirmations = confirmations;
    }

    /// <summary>The operation group this tool serves (one of <see cref="AdminOperationGroups"/>).</summary>
    protected abstract string Group { get; }

    /// <summary>Whether the tool's JSON schema carries an <c>operation</c> argument.</summary>
    protected virtual bool HasOperationArgument => true;

    /// <summary>
    /// Reads the <c>operation</c> argument. Weaker tool-calling models sometimes send the
    /// operation as a bare key instead (for example <c>{"status":"status"}</c>), so a single
    /// property whose name is an allowlisted operation of this group and whose value is the same
    /// name (or empty, <c>null</c> or <c>true</c>) is accepted as the operation.
    /// </summary>
    /// <param name="arguments">The tool-call arguments.</param>
    /// <param name="operation">The resolved operation name.</param>
    /// <returns><see langword="true"/> when an operation was resolved.</returns>
    private bool TryReadOperation(JsonElement arguments, out string operation)
    {
        operation = string.Empty;
        if (TryReadRequiredString(arguments, "operation", out var declared))
        {
            operation = declared;
            return true;
        }

        if (arguments.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        string? candidate = null;
        foreach (var property in arguments.EnumerateObject())
        {
            if (!AdminOperationCatalog.TryGet(property.Name, out var descriptor)
                || descriptor is null
                || !string.Equals(descriptor.Group, Group, StringComparison.Ordinal))
            {
                continue;
            }

            var matches = property.Value.ValueKind switch
            {
                JsonValueKind.Null => true,
                JsonValueKind.True => true,
                JsonValueKind.String => string.IsNullOrWhiteSpace(property.Value.GetString())
                    || string.Equals(property.Value.GetString(), property.Name, StringComparison.Ordinal),
                _ => false
            };

            if (!matches)
            {
                continue;
            }

            if (candidate is not null)
            {
                return false; // more than one plausible operation — do not guess
            }

            candidate = property.Name;
        }

        if (candidate is null)
        {
            return false;
        }

        operation = candidate;
        return true;
    }

    /// <summary>The fixed operation for tools whose schema carries no <c>operation</c> argument.</summary>
    protected virtual string DefaultOperation => string.Empty;

    /// <inheritdoc />
    protected override async Task<AiToolResult> ExecuteCoreAsync(
        AiToolExecutionContext context,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        AdminOperationDescriptor? descriptor;
        if (HasOperationArgument)
        {
            if (!TryReadOperation(arguments, out var operation)
                || !AdminOperationCatalog.TryGet(operation, out descriptor)
                || descriptor is null)
            {
                return Error(AiAdminToolDefinitions.InvalidOperationMessage(Group));
            }

            if (!string.Equals(descriptor.Group, Group, StringComparison.Ordinal))
            {
                return Error(
                    $"Operation '{descriptor.Name}' belongs to {AiAdminToolDefinitions.GroupToolName(descriptor.Group)}, not {Definition.Name}.");
            }
        }
        else if (!AdminOperationCatalog.TryGet(DefaultOperation, out descriptor) || descriptor is null)
        {
            return Error("The administration operation is unavailable.");
        }

        string? moduleId = null;
        if (descriptor.RequiresModuleId)
        {
            if (!TryReadRequiredString(arguments, "moduleId", out moduleId))
            {
                return Error("A moduleId argument is required.");
            }
        }
        else if (!TryReadOptionalString(arguments, "moduleId", out moduleId))
        {
            return Error("moduleId must be a string.");
        }

        string? component = null;
        if (descriptor.RequiresComponent)
        {
            if (!TryReadRequiredString(arguments, "component", out component)
                || !AdminOperationCatalog.IsComponentAllowed(component))
            {
                return Error(
                    $"A valid component argument is required ({string.Join(", ", AdminOperationCatalog.AllowedComponents)}).");
            }
        }
        else if (!TryReadOptionalString(arguments, "component", out component))
        {
            return Error("component must be a string.");
        }

        int? lines = null;
        string? level = null;
        if (string.Equals(descriptor.Group, AdminOperationGroups.Logs, StringComparison.Ordinal))
        {
            if (!TryReadOptionalInt(arguments, "lines", out lines, out var invalid) || invalid)
            {
                return Error("lines must be an integer between 1 and 500.");
            }

            if (!TryReadOptionalString(arguments, "level", out level))
            {
                return Error("level must be a string.");
            }
        }

        if (TryConsumeBudget(context) is { } budgetError)
        {
            return budgetError;
        }

        var request = new AdminOperationRequest
        {
            Operation = descriptor.Name,
            ModuleId = moduleId,
            Lines = lines,
            Level = level,
            Component = component,
            ConversationId = context.ConversationId
        };

        if (descriptor.Risk != AdminOperationRisk.Mutating)
        {
            return await InvokeCoreOperationAsync(request, cancellationToken);
        }

        if (_confirmations is null)
        {
            return Error(AiAdminToolDefinitions.OperationRefusedMessage);
        }

        var summary = AiAdminToolDefinitions.Describe(descriptor, moduleId, component);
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

/// <summary>Module lifecycle and inspection tool (<c>admin.module</c>).</summary>
internal sealed class AiAdminModuleTool : AiAdminGroupToolBase
{
    public AiAdminModuleTool(
        IDncModuleApi moduleApi,
        IAiAdminConfirmationService confirmations,
        ILogger<AiAdminModuleTool> logger)
        : base(
            AiAdminToolDefinitions.GetGroupDefinition(AdminOperationGroups.Module),
            moduleApi,
            confirmations,
            logger)
    {
    }

    protected override string Group => AdminOperationGroups.Module;
}

/// <summary>Server log tail tool (<c>admin.logs</c>).</summary>
internal sealed class AiAdminLogsTool : AiAdminGroupToolBase
{
    public AiAdminLogsTool(
        IDncModuleApi moduleApi,
        ILogger<AiAdminLogsTool> logger)
        : base(
            AiAdminToolDefinitions.GetGroupDefinition(AdminOperationGroups.Logs),
            moduleApi,
            confirmations: null,
            logger)
    {
    }

    protected override string Group => AdminOperationGroups.Logs;

    protected override bool HasOperationArgument => false;

    protected override string DefaultOperation => AdminOperationNames.LogsTail;
}

/// <summary>System status, component and data-store tool (<c>admin.system</c>).</summary>
internal sealed class AiAdminSystemTool : AiAdminGroupToolBase
{
    public AiAdminSystemTool(
        IDncModuleApi moduleApi,
        IAiAdminConfirmationService confirmations,
        ILogger<AiAdminSystemTool> logger)
        : base(
            AiAdminToolDefinitions.GetGroupDefinition(AdminOperationGroups.System),
            moduleApi,
            confirmations,
            logger)
    {
    }

    protected override string Group => AdminOperationGroups.System;
}

/// <summary>Default-content and backup maintenance tool (<c>admin.maintenance</c>).</summary>
internal sealed class AiAdminMaintenanceTool : AiAdminGroupToolBase
{
    public AiAdminMaintenanceTool(
        IDncModuleApi moduleApi,
        IAiAdminConfirmationService confirmations,
        ILogger<AiAdminMaintenanceTool> logger)
        : base(
            AiAdminToolDefinitions.GetGroupDefinition(AdminOperationGroups.Maintenance),
            moduleApi,
            confirmations,
            logger)
    {
    }

    protected override string Group => AdminOperationGroups.Maintenance;
}

/// <summary>Administration discovery tool (<c>admin.cli.help</c>) generated from the operation catalogue.</summary>
internal sealed class AdminCliHelpTool : AiAdminToolBase
{
    public AdminCliHelpTool(
        IDncModuleApi moduleApi,
        ILogger<AdminCliHelpTool> logger)
        : base(AiAdminToolDefinitions.GetHelpDefinition(), moduleApi, logger)
    {
    }

    /// <inheritdoc />
    protected override Task<AiToolResult> ExecuteCoreAsync(
        AiToolExecutionContext context,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        if (!TryReadOptionalString(arguments, "category", out var category))
        {
            return Task.FromResult(Error("category must be a string."));
        }

        return Task.FromResult(new AiToolResult
        {
            Content = AiAdminToolDefinitions.BuildHelpText(category)
        });
    }
}
