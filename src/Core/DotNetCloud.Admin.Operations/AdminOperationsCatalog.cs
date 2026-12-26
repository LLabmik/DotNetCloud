using System.Text.RegularExpressions;
using DotNetCloud.Core.Capabilities;

namespace DotNetCloud.Admin.Operations;

/// <summary>
/// The allowlist of administration operations and the server-side validation applied to every
/// request before it is dispatched.
/// </summary>
public static class AdminOperationsCatalog
{
    // \A...\z (not ^...$): '$' also matches before a trailing newline.
    private static readonly Regex ModuleIdPattern = new(
        @"\A[a-z0-9](?:[a-z0-9-]*[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]*[a-z0-9])?)+\z",
        RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(100));

    private static readonly HashSet<string> MutatingOperations = new(StringComparer.Ordinal)
    {
        AdminOperationNames.ModuleStart,
        AdminOperationNames.ModuleStop,
        AdminOperationNames.ModuleRestart,
        AdminOperationNames.ModuleRollback
    };

    private static readonly HashSet<string> ModuleOperations = new(StringComparer.Ordinal)
    {
        AdminOperationNames.ModuleInfo,
        AdminOperationNames.ModuleVerify,
        AdminOperationNames.ModuleStart,
        AdminOperationNames.ModuleStop,
        AdminOperationNames.ModuleRestart,
        AdminOperationNames.ModuleRollback
    };

    private static readonly HashSet<string> AllowedOperations = new(StringComparer.Ordinal)
    {
        AdminOperationNames.ModuleList,
        AdminOperationNames.ModuleInfo,
        AdminOperationNames.ModuleVerify,
        AdminOperationNames.ModuleStart,
        AdminOperationNames.ModuleStop,
        AdminOperationNames.ModuleRestart,
        AdminOperationNames.ModuleRollback,
        AdminOperationNames.LogsTail,
        AdminOperationNames.Version,
        AdminOperationNames.ServiceStatus
    };

    private static readonly HashSet<string> AllowedLogLevels = new(StringComparer.OrdinalIgnoreCase)
    {
        "Debug", "Info", "Information", "Warning", "Warn", "Error", "Fatal"
    };

    /// <summary>Gets every allowlisted operation name.</summary>
    public static IReadOnlyCollection<string> Allowed => AllowedOperations;

    /// <summary>Whether the operation changes system state and therefore needs confirmation.</summary>
    public static bool IsMutating(string? operation) =>
        !string.IsNullOrWhiteSpace(operation) && MutatingOperations.Contains(operation);

    /// <summary>Whether the operation targets a named installed module.</summary>
    public static bool RequiresModuleId(string? operation) =>
        !string.IsNullOrWhiteSpace(operation) && ModuleOperations.Contains(operation);

    /// <summary>Validates a request against the allowlist and typed arguments.</summary>
    public static bool TryValidate(
        AdminOperationRequest? request,
        out string errorMessage)
    {
        errorMessage = string.Empty;

        if (request is null)
        {
            errorMessage = "An administration operation is required.";
            return false;
        }

        if (!AllowedOperations.Contains(request.Operation))
        {
            errorMessage = "That administration operation is not allowed.";
            return false;
        }

        if (RequiresModuleId(request.Operation))
        {
            if (string.IsNullOrWhiteSpace(request.ModuleId) || !ModuleIdPattern.IsMatch(request.ModuleId))
            {
                errorMessage = "A valid module id is required for this operation.";
                return false;
            }
        }
        else if (!string.IsNullOrWhiteSpace(request.ModuleId))
        {
            errorMessage = "This operation does not take a module id.";
            return false;
        }

        if (request.Operation == AdminOperationNames.LogsTail)
        {
            if (request.Lines is not null
                && (request.Lines < 1 || request.Lines > AdminOperationLimits.MaxLogLines))
            {
                errorMessage =
                    $"The number of log lines must be between 1 and {AdminOperationLimits.MaxLogLines}.";
                return false;
            }

            if (!string.IsNullOrWhiteSpace(request.Level)
                && !AllowedLogLevels.Contains(request.Level.Trim()))
            {
                errorMessage = "The requested log level is not supported.";
                return false;
            }
        }
        else if (request.Lines is not null || !string.IsNullOrWhiteSpace(request.Level))
        {
            errorMessage = "This operation does not take log options.";
            return false;
        }

        return true;
    }

    /// <summary>Validates a module id without touching the database or filesystem.</summary>
    public static bool IsValidModuleId(string? moduleId) =>
        !string.IsNullOrWhiteSpace(moduleId) && ModuleIdPattern.IsMatch(moduleId);
}
