using System.Text.Json;
using DotNetCloud.Core.Admin;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Grpc.Core;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Modules.AI.Data.Services;

/// <summary>
/// The administration tool. Runs one allowlisted DotNetCloud administration operation through the
/// core's <c>IAdminOperations</c> capability on behalf of a signed-in administrator.
/// </summary>
/// <remarks>
/// <para>
/// Offered only when the conversation is in <c>admin</c> mode <em>and</em> the acting user holds the
/// Administrator role in the core (re-checked per call, never cached). Mutating operations are only
/// proposed: the tool returns a <c>confirmation_required</c> proposal and the operation runs only
/// after the administrator confirms it in the chat UI.
/// </para>
/// </remarks>
public sealed class AdminOperationsTool : IAiTool
{
    /// <summary>Tool name.</summary>
    public const string ToolName = "admin.operation";

    private readonly IDncModuleApi _coreApi;
    private readonly IModuleUserAssertionAccessor? _assertions;
    private readonly ILogger<AdminOperationsTool> _logger;

    /// <summary>Initializes a new instance of <see cref="AdminOperationsTool"/>.</summary>
    /// <param name="coreApi">The core module API client.</param>
    /// <param name="assertions">The verified end-user assertion accessor (ambient per request).</param>
    /// <param name="logger">Logger.</param>
    public AdminOperationsTool(
        IDncModuleApi coreApi,
        IModuleUserAssertionAccessor? assertions,
        ILogger<AdminOperationsTool> logger)
    {
        _coreApi = coreApi;
        _assertions = assertions;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => ToolName;

    /// <inheritdoc />
    public string Description =>
        "Runs one allowlisted DotNetCloud administration operation for the signed-in administrator. " +
        "Read-only operations: module.list, module.info, module.verify, logs.tail, version, " +
        "service.status. Mutating operations: module.start, module.stop, module.restart, " +
        "module.rollback — these are only proposed and do NOT run until the administrator presses " +
        "Confirm in the chat. Use this for the server's own modules, logs and version; use the " +
        "files tools for the user's documents.";

    /// <inheritdoc />
    public string ParametersJsonSchema => """
        {
          "type": "object",
          "properties": {
            "operation": {
              "type": "string",
              "enum": [
                "module.list",
                "module.info",
                "module.verify",
                "logs.tail",
                "version",
                "service.status",
                "module.start",
                "module.stop",
                "module.restart",
                "module.rollback"
              ],
              "description": "Allowlisted administration operation name."
            },
            "module": {
              "type": "string",
              "description": "Target module id for module.* operations (for example dotnetcloud.notes). Omit for other operations."
            },
            "lines": {
              "type": "integer",
              "description": "Number of newest log lines for logs.tail (1-200, default 50). Omit for other operations."
            }
          },
          "required": ["operation"]
        }
        """;

    /// <inheritdoc />
    public async Task<bool> IsAvailableAsync(AiToolRequestContext context, CancellationToken cancellationToken = default)
    {
        if (context is null || !string.Equals(context.Mode, "admin", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return await AdminOperationRunner.IsAdministratorAsync(
            _coreApi, _assertions, context.UserId, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<AiToolResult> ExecuteAsync(Guid userId, JsonElement args, CancellationToken ct)
    {
        // Re-check the administrator role on every execution: tool arguments or a stale schema
        // decision must never grant administration.
        if (!await AdminOperationRunner.IsAdministratorAsync(_coreApi, _assertions, userId, ct))
        {
            return AiToolResult.Error("ADMIN_REQUIRED", AdminOperationRunner.AdminRequiredMessage);
        }

        if (!TryReadInvocation(args, out var invocation, out var errorCode, out var errorMessage))
        {
            return AiToolResult.Error(errorCode, errorMessage);
        }

        AdminOperationCatalog.TryGet(invocation.Operation, out var definition);
        if (definition.Kind == AdminOperationKind.Mutating)
        {
            // Two-phase: propose only. The confirmation endpoint runs exactly this proposal.
            return new AiToolResult
            {
                Content = AdminOperationRunner.ConfirmationRequiredJson(invocation),
            };
        }

        _logger.LogDebug(
            "AI admin tool executing read-only operation {Operation} for user {UserId}",
            DotNetCloud.Core.LogSanitizer.Sanitize(invocation.Operation),
            userId);

        return await AdminOperationRunner.RunAsync(_coreApi, invocation, ct);
    }

    private static bool TryReadInvocation(
        JsonElement args,
        out AdminOperationInvocation invocation,
        out string errorCode,
        out string errorMessage)
    {
        invocation = null!;
        errorCode = string.Empty;
        errorMessage = string.Empty;

        if (args.ValueKind != JsonValueKind.Object
            || !args.TryGetProperty("operation", out var operationElement)
            || operationElement.ValueKind != JsonValueKind.String)
        {
            errorCode = "INVALID_ARGUMENTS";
            errorMessage = "The required argument 'operation' is missing.";
            return false;
        }

        string? moduleId = null;
        if (args.TryGetProperty("module", out var moduleElement) && moduleElement.ValueKind == JsonValueKind.String)
        {
            moduleId = moduleElement.GetString();
        }

        int? lines = null;
        if (args.TryGetProperty("lines", out var linesElement) && linesElement.ValueKind != JsonValueKind.Null)
        {
            if (linesElement.ValueKind != JsonValueKind.Number || !linesElement.TryGetInt32(out var parsedLines))
            {
                errorCode = "INVALID_ARGUMENTS";
                errorMessage = "The argument 'lines' must be an integer.";
                return false;
            }

            lines = parsedLines;
        }

        invocation = new AdminOperationInvocation(operationElement.GetString() ?? string.Empty, moduleId, lines);

        var validation = AdminOperationCatalog.Validate(invocation, out _);
        if (validation is not null)
        {
            errorCode = validation.ErrorCode;
            errorMessage = validation.ErrorMessage;
            return false;
        }

        return true;
    }
}

/// <summary>
/// Shared execution plumbing for administration operations: the administrator check, the two-phase
/// proposal JSON and the core call with its 30-second bound and error translation.
/// </summary>
internal static class AdminOperationRunner
{
    /// <summary>Upper bound on one administration operation (mutable so tests can shorten it).</summary>
    internal static TimeSpan OperationTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The core role name that grants administration.</summary>
    public const string AdministratorRole = "Administrator";

    /// <summary>Message returned when the acting user is not an administrator.</summary>
    public const string AdminRequiredMessage =
        "Administration operations require an administrator account.";

    /// <summary>Message returned when the core has not granted <c>IAdminOperations</c>.</summary>
    public const string CapabilityNotGrantedMessage =
        "The administrator has not granted the AI Assistant the admin operations capability (IAdminOperations).";

    /// <summary>Result status embedded in a mutating-operation proposal.</summary>
    public const string ConfirmationRequiredStatus = "confirmation_required";

    /// <summary>
    /// Checks that the acting user is the verified assertion and holds the Administrator role in the
    /// core. Fails closed when the role cannot be resolved.
    /// </summary>
    public static async Task<bool> IsAdministratorAsync(
        IDncModuleApi coreApi,
        IModuleUserAssertionAccessor? assertions,
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty)
        {
            return false;
        }

        var asserted = assertions?.GetCurrentUserId();
        if (asserted is { } assertedId && (assertedId == Guid.Empty || assertedId != userId))
        {
            return false;
        }

        try
        {
            var current = await coreApi.GetCurrentUserAsync(cancellationToken);
            if (current is null
                || !Guid.TryParse(current.UserId, out var resolvedUserId)
                || resolvedUserId != userId)
            {
                return false;
            }

            return current.Roles.Any(role =>
                string.Equals(role, AdministratorRole, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is RpcException or DncModuleApiException)
        {
            return false;
        }
    }

    /// <summary>Builds the proposal content returned to the model for a mutating operation.</summary>
    public static string ConfirmationRequiredJson(AdminOperationInvocation invocation)
        => JsonSerializer.Serialize(new
        {
            status = ConfirmationRequiredStatus,
            operation = invocation.Operation,
            module = invocation.ModuleId,
            lines = invocation.Lines,
            message =
                "This operation changes server state and has NOT run. The administrator must press " +
                "Confirm in the chat to execute exactly this operation; declining leaves the system unchanged.",
        });

    /// <summary>Executes one allowlisted operation through the core capability.</summary>
    public static async Task<AiToolResult> RunAsync(
        IDncModuleApi coreApi,
        AdminOperationInvocation invocation,
        CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(OperationTimeout);

        try
        {
            var result = await coreApi.ExecuteAdminOperationAsync(
                invocation.Operation,
                invocation.ModuleId,
                invocation.Lines,
                timeoutCts.Token);

            if (result.Success)
            {
                return new AiToolResult
                {
                    Content = JsonSerializer.Serialize(new
                    {
                        success = true,
                        operation = invocation.Operation,
                        module = invocation.ModuleId,
                        lines = invocation.Lines,
                        output = result.Output,
                        duration_ms = result.DurationMs,
                    }),
                };
            }

            return AiToolResult.Error(
                string.IsNullOrWhiteSpace(result.ErrorCode) ? "ADMIN_OPERATION_FAILED" : result.ErrorCode,
                string.IsNullOrWhiteSpace(result.ErrorMessage)
                    ? "The administration operation failed."
                    : result.ErrorMessage);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return AiToolResult.Error(
                "TIMEOUT",
                $"The administration operation did not complete within {OperationTimeout.TotalSeconds:0} seconds.");
        }
        catch (RpcException ex) when (HasErrorCode(ex, "CAP_NOT_GRANTED"))
        {
            return AiToolResult.Error("CAPABILITY_NOT_GRANTED", CapabilityNotGrantedMessage);
        }
        catch (RpcException ex) when (HasErrorCode(ex, "ADMIN_REQUIRED") || ex.StatusCode == StatusCode.PermissionDenied)
        {
            return AiToolResult.Error("ADMIN_REQUIRED", AdminRequiredMessage);
        }
        catch (DncModuleApiException ex) when (ex.Code == "CAP_NOT_GRANTED")
        {
            return AiToolResult.Error("CAPABILITY_NOT_GRANTED", CapabilityNotGrantedMessage);
        }
        catch (DncModuleApiException ex) when (ex.Code == "ADMIN_REQUIRED" || ex.StatusCode == 403)
        {
            return AiToolResult.Error("ADMIN_REQUIRED", AdminRequiredMessage);
        }
        catch (RpcException)
        {
            return AiToolResult.Error(
                "ADMIN_OPERATION_FAILED",
                "The administration operation could not be executed.");
        }
        catch (DncModuleApiException)
        {
            return AiToolResult.Error(
                "ADMIN_OPERATION_FAILED",
                "The administration operation could not be executed.");
        }
    }

    private static bool HasErrorCode(RpcException exception, string code)
        => string.Equals(exception.Trailers.GetValue("error-code"), code, StringComparison.Ordinal);
}
