using System.Text.RegularExpressions;

namespace DotNetCloud.Core.Admin;

/// <summary>
/// The closed allowlist of administration operations a module may request through
/// <c>IAdminOperations</c>. There is no pass-through: a name not present here is refused.
/// </summary>
public static class AdminOperationCatalog
{
    /// <summary>Lists installed modules and their lifecycle status.</summary>
    public const string ModuleList = "module.list";

    /// <summary>Shows one installed module's record (version, status, trust tier, grants).</summary>
    public const string ModuleInfo = "module.info";

    /// <summary>Checks one installed module's manifest file against its persisted record.</summary>
    public const string ModuleVerify = "module.verify";

    /// <summary>Asks the supervisor to start one module.</summary>
    public const string ModuleStart = "module.start";

    /// <summary>Asks the supervisor to stop one module.</summary>
    public const string ModuleStop = "module.stop";

    /// <summary>Asks the supervisor to restart one module.</summary>
    public const string ModuleRestart = "module.restart";

    /// <summary>Rolls one module back to the version retained by its last install.</summary>
    public const string ModuleRollback = "module.rollback";

    /// <summary>Tails the newest core log file.</summary>
    public const string LogsTail = "logs.tail";

    /// <summary>Reports the core version.</summary>
    public const string Version = "version";

    /// <summary>Reports the core service status (uptime, module counts).</summary>
    public const string ServiceStatus = "service.status";

    private const int MaxModuleIdLength = 120;
    private const int MinLogLines = 1;
    private const int MaxLogLines = 200;

    private static readonly Regex ModuleIdPattern = new(
        "^[a-z0-9][a-z0-9._-]*$",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private static readonly AdminOperationDefinition[] Definitions =
    [
        new(ModuleList, AdminOperationKind.ReadOnly, false, false, "List installed modules and their status."),
        new(ModuleInfo, AdminOperationKind.ReadOnly, true, false, "Show one installed module's record."),
        new(ModuleVerify, AdminOperationKind.ReadOnly, true, false, "Check one installed module's manifest against its record."),
        new(LogsTail, AdminOperationKind.ReadOnly, false, true, "Show the newest lines of the core log."),
        new(Version, AdminOperationKind.ReadOnly, false, false, "Show the DotNetCloud core version."),
        new(ServiceStatus, AdminOperationKind.ReadOnly, false, false, "Show the core service status."),
        new(ModuleStart, AdminOperationKind.Mutating, true, false, "Start one module."),
        new(ModuleStop, AdminOperationKind.Mutating, true, false, "Stop one module."),
        new(ModuleRestart, AdminOperationKind.Mutating, true, false, "Restart one module."),
        new(ModuleRollback, AdminOperationKind.Mutating, true, false, "Roll one module back to its previous version."),
    ];

    private static readonly Dictionary<string, AdminOperationDefinition> ByName =
        Definitions.ToDictionary(definition => definition.Name, StringComparer.Ordinal);

    /// <summary>All allowlisted operations, in display order.</summary>
    public static IReadOnlyList<AdminOperationDefinition> All { get; } = Definitions;

    /// <summary>Looks up one operation by its stable name.</summary>
    /// <param name="name">Candidate operation name.</param>
    /// <param name="definition">The definition when found.</param>
    /// <returns><see langword="true"/> when the name is on the allowlist.</returns>
    public static bool TryGet(string? name, out AdminOperationDefinition definition)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            definition = null!;
            return false;
        }

        return ByName.TryGetValue(name.Trim(), out definition!);
    }

    /// <summary>Validates the arguments of one invocation against its allowlist entry.</summary>
    /// <param name="invocation">The candidate invocation.</param>
    /// <param name="definition">The allowlist entry, when the operation is known.</param>
    /// <returns>An error result, or <see langword="null"/> when the invocation is valid.</returns>
    public static AdminOperationResult? Validate(
        AdminOperationInvocation invocation,
        out AdminOperationDefinition definition)
    {
        if (!TryGet(invocation.Operation, out definition))
        {
            return AdminOperationResult.Error(
                AdminOperationResult.UnknownOperation,
                $"Operation '{invocation.Operation}' is not an allowlisted administration operation.");
        }

        var moduleId = invocation.ModuleId?.Trim();
        if (definition.RequiresModule)
        {
            if (string.IsNullOrEmpty(moduleId))
            {
                return AdminOperationResult.Error(
                    AdminOperationResult.InvalidArguments,
                    $"Operation '{definition.Name}' requires a module id.");
            }

            if (moduleId.Length > MaxModuleIdLength || !ModuleIdPattern.IsMatch(moduleId))
            {
                return AdminOperationResult.Error(
                    AdminOperationResult.InvalidArguments,
                    "The module id is not a valid module identifier.");
            }
        }
        else if (!string.IsNullOrEmpty(moduleId))
        {
            return AdminOperationResult.Error(
                AdminOperationResult.InvalidArguments,
                $"Operation '{definition.Name}' does not take a module id.");
        }

        if (invocation.Lines is int lines)
        {
            if (!definition.AllowsLines)
            {
                return AdminOperationResult.Error(
                    AdminOperationResult.InvalidArguments,
                    $"Operation '{definition.Name}' does not take a line count.");
            }

            if (lines < MinLogLines || lines > MaxLogLines)
            {
                return AdminOperationResult.Error(
                    AdminOperationResult.InvalidArguments,
                    $"The line count must be between {MinLogLines} and {MaxLogLines}.");
            }
        }

        return null;
    }

    /// <summary>Clamps a requested line count into the supported range.</summary>
    /// <param name="lines">Requested line count, or <see langword="null"/> for the default.</param>
    /// <param name="defaultLines">Default when no count was requested.</param>
    /// <returns>The clamped line count.</returns>
    public static int ClampLines(int? lines, int defaultLines)
    {
        var requested = lines ?? defaultLines;
        return Math.Clamp(requested, MinLogLines, MaxLogLines);
    }
}
