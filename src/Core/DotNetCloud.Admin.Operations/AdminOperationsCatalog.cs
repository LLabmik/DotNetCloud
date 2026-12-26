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

    private static readonly HashSet<string> AllowedLogLevels = new(StringComparer.OrdinalIgnoreCase)
    {
        "Debug", "Info", "Information", "Warning", "Warn", "Error", "Fatal"
    };

    /// <summary>Gets every allowlisted operation name.</summary>
    public static IReadOnlyCollection<string> Allowed => AdminOperationCatalog.Allowed;

    /// <summary>Gets every allowlisted operation descriptor (name, group, summary, risk, arguments).</summary>
    public static IReadOnlyList<AdminOperationDescriptor> Descriptors => AdminOperationCatalog.All;

    /// <summary>Whether the operation changes system state and therefore needs confirmation.</summary>
    public static bool IsMutating(string? operation) =>
        AdminOperationCatalog.TryGet(operation, out var descriptor)
        && descriptor!.Risk == AdminOperationRisk.Mutating;

    /// <summary>
    /// Whether the operation is in the destructive tier. No destructive operation is on the
    /// allowlist in v1, so this is always <see langword="false"/> today.
    /// </summary>
    public static bool IsDestructive(string? operation) =>
        AdminOperationCatalog.TryGet(operation, out var descriptor)
        && descriptor!.Risk == AdminOperationRisk.Destructive;

    /// <summary>Whether the operation targets a named installed module.</summary>
    public static bool RequiresModuleId(string? operation) =>
        AdminOperationCatalog.TryGet(operation, out var descriptor)
        && descriptor!.RequiresModuleId;

    /// <summary>Whether the operation targets a named component.</summary>
    public static bool RequiresComponent(string? operation) =>
        AdminOperationCatalog.TryGet(operation, out var descriptor)
        && descriptor!.RequiresComponent;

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

        if (!AdminOperationCatalog.TryGet(request.Operation, out var descriptor))
        {
            errorMessage = "That administration operation is not allowed.";
            return false;
        }

        if (descriptor!.RequiresModuleId)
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

        if (descriptor.RequiresComponent)
        {
            if (!AdminOperationCatalog.IsComponentAllowed(request.Component))
            {
                errorMessage =
                    $"A valid component is required for this operation ({string.Join(", ", AdminOperationCatalog.AllowedComponents)}).";
                return false;
            }
        }
        else if (!string.IsNullOrWhiteSpace(request.Component))
        {
            errorMessage = "This operation does not take a component.";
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
