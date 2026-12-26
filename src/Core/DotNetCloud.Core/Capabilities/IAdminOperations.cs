namespace DotNetCloud.Core.Capabilities;

/// <summary>
/// Privileged capability that lets an authorised administrator perform a narrow,
/// allowlisted set of DotNetCloud administration operations through a module.
/// </summary>
/// <remarks>
/// <para>
/// <b>Capability tier:</b> Privileged. The module must be granted this capability by an
/// administrator, and every call is additionally checked for the acting user's
/// <see cref="Authorization.SystemRoleNames.Administrator"/> role. The role is the grant for
/// the operation itself; there is no user-consent scope.
/// </para>
/// <para>
/// Only named operations with typed arguments are accepted. There is no shell, process spawn
/// or arbitrary argument concatenation. Mutating operations are proposed to the user for an
/// explicit confirmation before they are executed.
/// </para>
/// </remarks>
public interface IAdminOperations : ICapabilityInterface
{
    /// <summary>
    /// Executes one allowlisted administration operation for the asserted administrator.
    /// </summary>
    /// <param name="actingUserId">The acting user (from the verified assertion).</param>
    /// <param name="request">The named operation and its typed arguments.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// The outcome; a refusal or missing administrator role is reported as
    /// <see cref="AdminOperationStatus.Forbidden"/> or <see cref="AdminOperationStatus.Refused"/>.
    /// </returns>
    Task<AdminOperationResult> ExecuteAsync(
        Guid actingUserId,
        AdminOperationRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// The named administration operations the assistant and CLI share.
/// </summary>
public static class AdminOperationNames
{
    /// <summary>List installed modules (<c>module list</c>).</summary>
    public const string ModuleList = "module.list";

    /// <summary>Show one installed module's record (<c>module info</c>).</summary>
    public const string ModuleInfo = "module.info";

    /// <summary>Verify one installed module's files against its install receipt (<c>module verify</c>).</summary>
    public const string ModuleVerify = "module.verify";

    /// <summary>Start an installed module (<c>module start</c>).</summary>
    public const string ModuleStart = "module.start";

    /// <summary>Stop an installed module (<c>module stop</c>).</summary>
    public const string ModuleStop = "module.stop";

    /// <summary>Restart an installed module (<c>module restart</c>).</summary>
    public const string ModuleRestart = "module.restart";

    /// <summary>Roll an installed module back to its previous version (<c>module rollback</c>).</summary>
    public const string ModuleRollback = "module.rollback";

    /// <summary>Tail the server log (<c>logs tail</c>).</summary>
    public const string LogsTail = "logs.tail";

    /// <summary>Report the server and framework version (<c>version</c>).</summary>
    public const string Version = "version";

    /// <summary>Report service and listener status (<c>service status</c>).</summary>
    public const string ServiceStatus = "service.status";

    /// <summary>Report the overall status with the installed module summary (<c>status</c>).</summary>
    public const string Status = "status";

    /// <summary>Check one component's status (<c>component status</c>).</summary>
    public const string ComponentStatus = "component.status";

    /// <summary>Explain how to restart one server component (<c>component restart</c>).</summary>
    public const string ComponentRestart = "component.restart";

    /// <summary>List provisioned module data stores (<c>datastore status</c>).</summary>
    public const string DatastoreStatus = "datastore.status";

    /// <summary>Provision an isolated module's schema and principal (<c>datastore provision</c>).</summary>
    public const string DatastoreProvision = "datastore.provision";

    /// <summary>Rotate an isolated module principal's credentials (<c>datastore rotate</c>).</summary>
    public const string DatastoreRotate = "datastore.rotate";

    /// <summary>Show the default user content template state (<c>files default-content status</c>).</summary>
    public const string DefaultContentStatus = "files.default_content.status";

    /// <summary>Validate the default user content template (<c>files default-content validate</c>).</summary>
    public const string DefaultContentValidate = "files.default_content.validate";

    /// <summary>Converge the default user content template (<c>files default-content reconcile</c>).</summary>
    public const string DefaultContentReconcile = "files.default_content.reconcile";

    /// <summary>Seed the stock default content folders (<c>files default-content seed-defaults</c>).</summary>
    public const string DefaultContentSeedDefaults = "files.default_content.seed_defaults";

    /// <summary>Copy the packaged seed tree into the template (<c>files default-content sync-seed</c>).</summary>
    public const string DefaultContentSyncSeed = "files.default_content.sync_seed";

    /// <summary>Report the last backup status and manifest summary (<c>backup manifest</c>).</summary>
    public const string BackupManifest = "backup.manifest";

    /// <summary>Start a server-side backup (<c>backup</c>).</summary>
    public const string BackupCreate = "backup.create";
}

/// <summary>
/// Limits applied to every administration operation and to an assistant turn.
/// </summary>
public static class AdminOperationLimits
{
    /// <summary>Maximum number of administration operations requested from one user message.</summary>
    public const int MaxOperationsPerMessage = 3;

    /// <summary>Maximum wall-clock time one operation may run.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>Maximum estimated tokens of model-facing output.</summary>
    public const int MaxOutputTokens = 1_500;

    /// <summary>Conservative character cap used to keep output within the token budget.</summary>
    public const int MaxOutputChars = 6_000;

    /// <summary>Maximum number of log lines a single tail may return.</summary>
    public const int MaxLogLines = 500;
}

/// <summary>
/// Status of an administration operation.
/// </summary>
public enum AdminOperationStatus
{
    /// <summary>The operation completed successfully.</summary>
    Succeeded = 0,

    /// <summary>The request named an operation or argument outside the allowlist.</summary>
    Refused = 1,

    /// <summary>The acting user is not an administrator or the call is not permitted.</summary>
    Forbidden = 2,

    /// <summary>The requested module or resource does not exist.</summary>
    NotFound = 3,

    /// <summary>The operation failed or timed out.</summary>
    Failed = 4
}

/// <summary>
/// A named, typed administration operation request.
/// </summary>
public sealed record AdminOperationRequest
{
    /// <summary>One of the <see cref="AdminOperationNames"/> constants.</summary>
    public required string Operation { get; init; }

    /// <summary>Target module id for module operations.</summary>
    public string? ModuleId { get; init; }

    /// <summary>Number of log lines for <see cref="AdminOperationNames.LogsTail"/>.</summary>
    public int? Lines { get; init; }

    /// <summary>Optional minimum level for <see cref="AdminOperationNames.LogsTail"/>.</summary>
    public string? Level { get; init; }

    /// <summary>Component name for <see cref="AdminOperationNames.ComponentStatus"/> and
    /// <see cref="AdminOperationNames.ComponentRestart"/> (one of
    /// <see cref="AdminOperationCatalog.AllowedComponents"/>).</summary>
    public string? Component { get; init; }

    /// <summary>Optional conversation id used to correlate audit records.</summary>
    public Guid? ConversationId { get; init; }
}

/// <summary>
/// The outcome of an administration operation.
/// </summary>
public sealed record AdminOperationResult
{
    /// <summary>The operation that was requested.</summary>
    public required string Operation { get; init; }

    /// <summary>The outcome status.</summary>
    public required AdminOperationStatus Status { get; init; }

    /// <summary>Model-facing output when the operation succeeded.</summary>
    public string? Output { get; init; }

    /// <summary>Caller-safe error message when the operation did not succeed.</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>Elapsed time for the operation, when known.</summary>
    public TimeSpan? Duration { get; init; }

    /// <summary>Whether the operation completed successfully.</summary>
    public bool Succeeded => Status == AdminOperationStatus.Succeeded;

    /// <summary>Creates a successful result.</summary>
    public static AdminOperationResult Success(string operation, string output, TimeSpan? duration = null) =>
        new()
        {
            Operation = operation,
            Status = AdminOperationStatus.Succeeded,
            Output = output,
            Duration = duration
        };

    /// <summary>Creates a refused or forbidden result.</summary>
    public static AdminOperationResult Denied(
        string operation,
        AdminOperationStatus status,
        string errorMessage,
        TimeSpan? duration = null) =>
        new()
        {
            Operation = operation,
            Status = status,
            ErrorMessage = errorMessage,
            Duration = duration
        };

    /// <summary>Creates a non-success result.</summary>
    public static AdminOperationResult Failure(
        string operation,
        AdminOperationStatus status,
        string errorMessage,
        TimeSpan? duration = null) =>
        Denied(operation, status, errorMessage, duration);
}
