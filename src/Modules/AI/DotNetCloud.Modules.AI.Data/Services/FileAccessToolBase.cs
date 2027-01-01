using System.Text.Json;
using DotNetCloud.Core;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Grpc.Core;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Modules.AI.Data.Services;

/// <summary>
/// Shared plumbing for the read-only Files tools: the acting user is bound to the verified
/// assertion, core file-API failures are translated into safe tool results (never an existence
/// oracle, never a crash) and a missing <c>files:read</c> consent produces a clear message.
/// </summary>
public abstract class FileAccessToolBase : IAiTool
{
    /// <summary>Consent-required message shown to the model (and relayed to the user).</summary>
    public const string ConsentRequiredMessage =
        "The assistant needs permission to read your files. Ask the user to grant the files:read " +
        "consent for the AI Assistant in the module consent settings, then try again.";

    /// <summary>Message used when the administrator has not granted the Files capability.</summary>
    public const string CapabilityNotGrantedMessage =
        "The administrator has not granted the AI Assistant access to Files (IFileDirectory capability).";

    /// <summary>One answer for "not found" and "no permission" — there is no existence oracle.</summary>
    public const string NotAvailableMessage = "The requested file is not available.";

    /// <summary>The core module API client (all file calls are brokered by the core).</summary>
    protected IDncModuleApi CoreApi { get; }

    /// <summary>Logger.</summary>
    protected ILogger Logger { get; }

    private readonly IModuleUserAssertionAccessor? _assertions;

    /// <summary>Initializes a new instance of <see cref="FileAccessToolBase"/>.</summary>
    /// <param name="coreApi">The core module API client.</param>
    /// <param name="assertions">The verified end-user assertion accessor (ambient per request).</param>
    /// <param name="logger">Logger.</param>
    protected FileAccessToolBase(
        IDncModuleApi coreApi,
        IModuleUserAssertionAccessor? assertions,
        ILogger logger)
    {
        CoreApi = coreApi;
        _assertions = assertions;
        Logger = logger;
    }

    /// <inheritdoc />
    public abstract string Name { get; }

    /// <inheritdoc />
    public abstract string Description { get; }

    /// <inheritdoc />
    public abstract string ParametersJsonSchema { get; }

    /// <summary>
    /// Read-only file tools are offered for every normal-mode request; consent and permission are
    /// enforced by the core on every call, so a missing consent turns into a clear message at
    /// execution time. Admin-mode conversations have a disjoint tool set: the file tools are not
    /// offered there, so a document can never be read in the same turn that can administer the server.
    /// </summary>
    public virtual Task<bool> IsAvailableAsync(AiToolRequestContext context, CancellationToken cancellationToken = default)
        => Task.FromResult(!string.Equals(context?.Mode, "admin", StringComparison.OrdinalIgnoreCase));

    /// <inheritdoc />
    public abstract Task<AiToolResult> ExecuteAsync(Guid userId, JsonElement args, CancellationToken ct);

    /// <summary>
    /// Runs one file-tool call with the identity, consent and error translation guarantees.
    /// </summary>
    /// <param name="userId">The acting user (from the verified assertion, never from model arguments).</param>
    /// <param name="action">The tool body.</param>
    /// <param name="ct">Cancellation token.</param>
    protected async Task<AiToolResult> RunGuardedAsync(
        Guid userId,
        Func<Guid, CancellationToken, Task<AiToolResult>> action,
        CancellationToken ct)
    {
        // The acting user must be the verified assertion. Resolved per call, never cached.
        var asserted = _assertions?.GetCurrentUserId();
        if (asserted is { } assertedId
            && (assertedId == Guid.Empty || assertedId != userId))
        {
            return AiToolResult.Error("IDENTITY_MISMATCH", "The acting user does not match the verified identity.");
        }

        if (userId == Guid.Empty)
        {
            return AiToolResult.Error("UNAUTHENTICATED", "Authentication is required.");
        }

        try
        {
            return await action(userId, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (RpcException ex) when (HasErrorCode(ex, "MODULE_CONSENT_REQUIRED"))
        {
            return AiToolResult.Error("CONSENT_REQUIRED", ConsentRequiredMessage);
        }
        catch (RpcException ex) when (HasErrorCode(ex, "CAP_NOT_GRANTED"))
        {
            return AiToolResult.Error("CAPABILITY_NOT_GRANTED", CapabilityNotGrantedMessage);
        }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.NotFound or StatusCode.PermissionDenied)
        {
            return AiToolResult.Error("NOT_FOUND", NotAvailableMessage);
        }
        catch (DncModuleApiException ex) when (ex.Code == "MODULE_CONSENT_REQUIRED")
        {
            return AiToolResult.Error("CONSENT_REQUIRED", ConsentRequiredMessage);
        }
        catch (DncModuleApiException ex) when (ex.Code == "CAP_NOT_GRANTED")
        {
            return AiToolResult.Error("CAPABILITY_NOT_GRANTED", CapabilityNotGrantedMessage);
        }
        catch (DncModuleApiException ex) when (ex.StatusCode is 403 or 404)
        {
            return AiToolResult.Error("NOT_FOUND", NotAvailableMessage);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "AI file tool {ToolName} failed", LogSanitizer.Sanitize(Name));
            return AiToolResult.Error("FILE_ACCESS_FAILED", "File access failed.");
        }
    }

    private static bool HasErrorCode(RpcException ex, string code)
        => string.Equals(ex.Trailers.GetValue("error-code"), code, StringComparison.Ordinal)
            || ex.Status.Detail.Contains(code, StringComparison.Ordinal);
}
