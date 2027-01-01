namespace DotNetCloud.Core.Admin;

/// <summary>
/// Whether an admin operation only reads server state or changes it.
/// </summary>
public enum AdminOperationKind
{
    /// <summary>Reads server state; safe to run without asking the administrator again.</summary>
    ReadOnly = 0,

    /// <summary>
    /// Changes server state. An assistant must show the exact proposal to the administrator and
    /// execute it only after their explicit confirmation.
    /// </summary>
    Mutating = 1
}

/// <summary>
/// One allowlisted administration operation.
/// </summary>
/// <param name="Name">Stable operation name (for example <c>module.restart</c>).</param>
/// <param name="Kind">Read-only or mutating.</param>
/// <param name="RequiresModule">Whether the operation requires a target module id.</param>
/// <param name="AllowsLines">Whether the operation accepts a line count (only <c>logs.tail</c>).</param>
/// <param name="Description">Human-readable summary shown to the administrator.</param>
public sealed record AdminOperationDefinition(
    string Name,
    AdminOperationKind Kind,
    bool RequiresModule,
    bool AllowsLines,
    string Description);

/// <summary>
/// A validated request to execute one allowlisted administration operation.
/// </summary>
/// <param name="Operation">The operation name from <see cref="AdminOperationCatalog"/>.</param>
/// <param name="ModuleId">Target module id for module-scoped operations; otherwise <see langword="null"/>.</param>
/// <param name="Lines">Requested line count for <c>logs.tail</c>; otherwise <see langword="null"/>.</param>
public sealed record AdminOperationInvocation(string Operation, string? ModuleId = null, int? Lines = null);

/// <summary>
/// The outcome of one administration operation. Output is already length-capped and scrubbed.
/// </summary>
/// <param name="Success">Whether the operation completed successfully.</param>
/// <param name="Output">Result text, empty on failure.</param>
/// <param name="ErrorCode">Stable error code on failure; empty on success.</param>
/// <param name="ErrorMessage">Human-readable failure reason; empty on success.</param>
public sealed record AdminOperationResult(bool Success, string Output, string ErrorCode, string ErrorMessage)
{
    /// <summary>Stable error code when the operation name is not on the allowlist.</summary>
    public const string UnknownOperation = "UNKNOWN_OPERATION";

    /// <summary>Stable error code when required arguments are missing or malformed.</summary>
    public const string InvalidArguments = "INVALID_ARGUMENTS";

    /// <summary>Stable error code when the target module is not installed.</summary>
    public const string NotFound = "NOT_FOUND";

    /// <summary>Stable error code when the operation is refused by policy (for example a required module).</summary>
    public const string Refused = "REFUSED";

    /// <summary>Stable error code when the operation failed while executing.</summary>
    public const string Failed = "FAILED";

    /// <summary>Creates a successful result.</summary>
    /// <param name="output">Operation output (will be capped and scrubbed).</param>
    /// <returns>A success result.</returns>
    public static AdminOperationResult Ok(string output) => new(true, output, string.Empty, string.Empty);

    /// <summary>Creates a failed result.</summary>
    /// <param name="errorCode">Stable error code.</param>
    /// <param name="errorMessage">Human-readable reason.</param>
    /// <returns>A failure result.</returns>
    public static AdminOperationResult Error(string errorCode, string errorMessage)
        => new(false, string.Empty, errorCode, errorMessage);
}
