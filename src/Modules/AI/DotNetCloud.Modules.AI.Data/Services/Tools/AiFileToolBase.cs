using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Errors;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Grpc.Core;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Modules.AI.Data.Services.Tools;

/// <summary>
/// Shared execution, audit and fail-closed error handling for read-only AI file tools.
/// </summary>
internal abstract class AiFileToolBase : IAiTool
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly IDncModuleApi _moduleApi;
    private readonly IAuditLogger _auditLogger;
    private readonly ILogger<AiFileToolBase> _logger;

    protected AiFileToolBase(
        IDncModuleApi moduleApi,
        IAuditLogger auditLogger,
        ILogger<AiFileToolBase> logger)
    {
        ArgumentNullException.ThrowIfNull(moduleApi);
        ArgumentNullException.ThrowIfNull(auditLogger);
        ArgumentNullException.ThrowIfNull(logger);

        _moduleApi = moduleApi;
        _auditLogger = auditLogger;
        _logger = logger;
    }

    /// <inheritdoc />
    public abstract LlmToolDefinition Definition { get; }

    /// <summary>Message returned for failed or inaccessible file operations.</summary>
    protected virtual string FailureMessage => AiFileToolDefaults.FileAccessUnavailableMessage;

    /// <summary>Consent scope required when the core refuses the call for missing consent.</summary>
    protected virtual string RequiredScope => AiFileToolDefaults.FilesReadScope;

    /// <summary>The core module API client.</summary>
    protected IDncModuleApi ModuleApi => _moduleApi;

    /// <inheritdoc />
    public virtual bool IsAvailable(AiToolExecutionContext context)
        => context.Caller.Type == CallerType.User
           && context.Caller.UserId != Guid.Empty
           && string.Equals(
               ConversationModes.Normalize(context.Mode),
               ConversationModes.Chat,
               StringComparison.Ordinal);

    /// <inheritdoc />
    public async Task<AiToolResult> ExecuteAsync(
        AiToolExecutionContext context,
        JsonElement arguments,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!IsAvailable(context))
        {
            return ErrorResult(FailureMessage);
        }

        try
        {
            return await ExecuteCoreAsync(context, arguments, cancellationToken);
        }
        catch (AiFileConsentRequiredException)
        {
            return new AiToolResult
            {
                Content = RequiredScope == AiFileWriteDefaults.FilesWriteScope
                    ? AiFileWriteDefaults.ConsentRequiredMessage
                    : AiFileToolDefaults.ConsentRequiredMessage,
                IsError = false,
                ConsentRequired = true,
                RequiredScopes = [RequiredScope]
            };
        }
        catch (AiFileCapabilityNotGrantedException)
        {
            return ErrorResult(RequiredScope == AiFileWriteDefaults.FilesWriteScope
                ? AiFileWriteDefaults.CapabilityNotGrantedMessage
                : AiFileToolDefaults.CapabilityNotGrantedMessage);
        }
        catch (AiFileReadOnlyException)
        {
            return ErrorResult(AiFileWriteDefaults.FileReadOnlyMessage);
        }
        catch (AiFileWriteValidationException validation)
        {
            return ErrorResult(validation.Message);
        }
        catch (AiFileNotAccessibleException)
        {
            return ErrorResult(FailureMessage);
        }
        catch (AiFileAccessException)
        {
            return ErrorResult(FailureMessage);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "AI file tool {ToolName} failed with {ExceptionType}",
                Definition.Name,
                ex.GetType().Name);
            return ErrorResult(FailureMessage);
        }
    }

    /// <summary>Runs the tool's core operation for an authenticated caller.</summary>
    protected abstract Task<AiToolResult> ExecuteCoreAsync(
        AiToolExecutionContext context,
        JsonElement arguments,
        CancellationToken cancellationToken);

    /// <summary>Invokes the core module API and maps consent/capability/not-found failures.</summary>
    protected async Task<T> InvokeCoreAsync<T>(
        Func<Task<T>> call,
        CancellationToken cancellationToken)
    {
        try
        {
            return await call();
        }
        catch (RpcException ex)
        {
            throw Translate(ex);
        }
        catch (DncModuleApiException ex)
        {
            throw Translate(ex);
        }
    }

    /// <summary>Writes one audit row for a file-tool access.</summary>
    protected async Task AuditAsync(
        AiToolExecutionContext context,
        Guid entityId,
        string entityType,
        string description,
        CancellationToken cancellationToken)
    {
        try
        {
            await _auditLogger.LogAsync(new AuditEntry
            {
                Caller = context.Caller,
                ModuleId = AiFileToolDefaults.ModuleId,
                Action = AuditAction.Read,
                EntityType = entityType,
                EntityId = entityId,
                Description = description
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                "AI file tool audit failed with {ExceptionType}",
                ex.GetType().Name);
        }
    }

    /// <summary>Serializes a metadata result.</summary>
    protected static AiToolResult JsonResult(object value)
        => new()
        {
            Content = JsonSerializer.Serialize(value, JsonOptions),
            IsError = false
        };

    /// <summary>
    /// Serializes a metadata result inside the untrusted document envelope. File and folder names
    /// are user-controlled (and may come from other users' shared folders), so metadata is treated
    /// as data exactly like file content.
    /// </summary>
    protected static AiToolResult UntrustedJsonResult(string source, object value)
        => new()
        {
            Content = AiFileText.WrapUntrustedDocument(source, "metadata.json", JsonSerializer.Serialize(value, JsonOptions)),
            IsError = false
        };

    /// <summary>Creates a failed result with a caller-safe message.</summary>
    protected static AiToolResult ErrorResult(string message, bool isError = true)
        => new() { Content = message, IsError = isError };

    /// <summary>Projects a core file node to the compact metadata shape used by tools.</summary>
    protected static FileSummary ToSummary(DncFileNode node)
        => new(
            node.Id,
            node.Name,
            (node.NodeType ?? string.Empty).ToLowerInvariant(),
            node.MimeType ?? string.Empty,
            node.Size,
            node.ParentId ?? string.Empty,
            node.UpdatedAt ?? string.Empty);

    protected static bool TryGetProperty(JsonElement arguments, string name, out JsonElement value)
    {
        if (arguments.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (var property in arguments.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    protected static string? GetStringOption(JsonElement arguments, string name, out bool invalid)
    {
        invalid = false;
        if (!TryGetProperty(arguments, name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            invalid = true;
            return null;
        }

        return value.GetString();
    }

    protected static bool TryGetIntOption(
        JsonElement arguments,
        string name,
        out int? value,
        out bool invalid)
    {
        value = null;
        invalid = false;
        if (!TryGetProperty(arguments, name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var number))
        {
            value = number;
            return true;
        }

        if (element.ValueKind == JsonValueKind.String
            && int.TryParse(
                element.GetString(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var parsed))
        {
            value = parsed;
            return true;
        }

        invalid = true;
        return false;
    }

    private static Exception Translate(RpcException exception)
    {
        if (IsConsentRequired(exception))
        {
            return new AiFileConsentRequiredException();
        }

        if (IsCapabilityNotGranted(exception))
        {
            return new AiFileCapabilityNotGrantedException();
        }

        if (exception.StatusCode == StatusCode.FailedPrecondition
            && (exception.Status.Detail?.Contains("FILE_READ_ONLY", StringComparison.Ordinal) ?? false))
        {
            return new AiFileReadOnlyException();
        }

        if (exception.StatusCode is StatusCode.NotFound or StatusCode.PermissionDenied)
        {
            return new AiFileNotAccessibleException();
        }

        return new AiFileAccessException();
    }

    private static Exception Translate(DncModuleApiException exception)
    {
        if (string.Equals(exception.Code, ErrorCodes.ModuleConsentRequired, StringComparison.Ordinal))
        {
            return new AiFileConsentRequiredException();
        }

        if (string.Equals(exception.Code, ErrorCodes.CapabilityNotGranted, StringComparison.Ordinal))
        {
            return new AiFileCapabilityNotGrantedException();
        }

        if (exception.StatusCode is 403 or 404)
        {
            return new AiFileNotAccessibleException();
        }

        return new AiFileAccessException();
    }

    private static bool IsConsentRequired(RpcException exception)
        => exception.StatusCode == StatusCode.PermissionDenied
            && (string.Equals(
                    exception.Trailers?.GetValue("error-code"),
                    ErrorCodes.ModuleConsentRequired,
                    StringComparison.Ordinal)
                || (exception.Status.Detail?.Contains(
                    ErrorCodes.ModuleConsentRequired,
                    StringComparison.Ordinal) ?? false));

    private static bool IsCapabilityNotGranted(RpcException exception)
        => exception.StatusCode == StatusCode.PermissionDenied
            && (string.Equals(
                    exception.Trailers?.GetValue("error-code"),
                    ErrorCodes.CapabilityNotGranted,
                    StringComparison.Ordinal)
                || (exception.Status.Detail?.Contains(
                    ErrorCodes.CapabilityNotGranted,
                    StringComparison.Ordinal) ?? false));
}

/// <summary>Compact metadata for one file or folder returned to the model.</summary>
internal sealed record FileSummary(
    string Id,
    string Name,
    string Type,
    string MimeType,
    long Size,
    string ParentId,
    string UpdatedAt);

internal sealed class AiFileConsentRequiredException : Exception
{
}

internal sealed class AiFileCapabilityNotGrantedException : Exception
{
}

internal sealed class AiFileNotAccessibleException : Exception
{
}

internal sealed class AiFileAccessException : Exception
{
}

internal sealed class AiFileReadOnlyException : Exception
{
}
