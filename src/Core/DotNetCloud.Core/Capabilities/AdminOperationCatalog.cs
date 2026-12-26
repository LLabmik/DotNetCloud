namespace DotNetCloud.Core.Capabilities;

/// <summary>
/// Risk classification of an administration operation, mirroring the Admin CLI console's
/// <c>ReadOnly</c> / <c>Mutating</c> / <c>Destructive</c> tiers.
/// </summary>
public enum AdminOperationRisk
{
    /// <summary>Inspects state only; runs without a user confirmation.</summary>
    ReadOnly = 0,

    /// <summary>Changes system state; proposed to the user for explicit confirmation.</summary>
    Mutating = 1,

    /// <summary>Irreversible or potentially data-destroying; not offered to the assistant in v1.</summary>
    Destructive = 2
}

/// <summary>
/// One allowlisted administration operation: its name, the assistant tool group that offers it,
/// a one-line summary, the typed arguments it accepts and its risk tier. This is the single source
/// of truth shared by the core validator and the assistant's discovery tool.
/// </summary>
/// <param name="Name">The operation name (one of <see cref="AdminOperationNames"/>).</param>
/// <param name="Group">The assistant tool group (<see cref="AdminOperationGroups"/>).</param>
/// <param name="Summary">One-line description safe to show to an administrator.</param>
/// <param name="Risk">The risk tier.</param>
/// <param name="RequiresModuleId">Whether the operation targets an installed module.</param>
/// <param name="RequiresComponent">Whether the operation targets a named component.</param>
/// <param name="Arguments">Human-readable argument summary for the discovery tool.</param>
public sealed record AdminOperationDescriptor(
    string Name,
    string Group,
    string Summary,
    AdminOperationRisk Risk,
    bool RequiresModuleId = false,
    bool RequiresComponent = false,
    string Arguments = "");

/// <summary>The assistant tool groups that administration operations are advertised under.</summary>
public static class AdminOperationGroups
{
    /// <summary>Module lifecycle and inspection (<c>admin.module</c>).</summary>
    public const string Module = "module";

    /// <summary>Server log tailing (<c>admin.logs</c>).</summary>
    public const string Logs = "logs";

    /// <summary>Version, service, component and data-store status (<c>admin.system</c>).</summary>
    public const string System = "system";

    /// <summary>Default user content and backups (<c>admin.maintenance</c>).</summary>
    public const string Maintenance = "maintenance";

    /// <summary>Every group name.</summary>
    public static IReadOnlyList<string> All { get; } = [Module, Logs, System, Maintenance];
}

/// <summary>
/// The catalogue of allowlisted administration operations: the allowlist, the risk tiers, the
/// typed argument requirements and the component allowlist. The core validates every request
/// against this catalogue and the assistant's <c>admin.cli.help</c> tool is generated from it.
/// </summary>
public static class AdminOperationCatalog
{
    /// <summary>Components that <c>component.status</c> / <c>component.restart</c> accept.</summary>
    public static IReadOnlyList<string> AllowedComponents { get; } =
        ["database", "server", "modules", "signalr", "grpc"];

    /// <summary>Every allowlisted operation, in display order.</summary>
    public static IReadOnlyList<AdminOperationDescriptor> All { get; } =
    [
        new(AdminOperationNames.ModuleList, AdminOperationGroups.Module,
            "List installed modules with version, status, trust tier and capability count.",
            AdminOperationRisk.ReadOnly),

        new(AdminOperationNames.ModuleInfo, AdminOperationGroups.Module,
            "Show one installed module's record, manifest and install receipt summary.",
            AdminOperationRisk.ReadOnly, RequiresModuleId: true, Arguments: "moduleId"),

        new(AdminOperationNames.ModuleVerify, AdminOperationGroups.Module,
            "Verify one installed module's manifest and entry point against its install receipt.",
            AdminOperationRisk.ReadOnly, RequiresModuleId: true, Arguments: "moduleId"),

        new(AdminOperationNames.ModuleStart, AdminOperationGroups.Module,
            "Start an installed module (mutating — requires user confirmation).",
            AdminOperationRisk.Mutating, RequiresModuleId: true, Arguments: "moduleId"),

        new(AdminOperationNames.ModuleStop, AdminOperationGroups.Module,
            "Stop an installed module (mutating — requires user confirmation).",
            AdminOperationRisk.Mutating, RequiresModuleId: true, Arguments: "moduleId"),

        new(AdminOperationNames.ModuleRestart, AdminOperationGroups.Module,
            "Restart an installed module (mutating — requires user confirmation).",
            AdminOperationRisk.Mutating, RequiresModuleId: true, Arguments: "moduleId"),

        new(AdminOperationNames.ModuleRollback, AdminOperationGroups.Module,
            "Roll an installed module back to its previous version (mutating — requires user confirmation).",
            AdminOperationRisk.Mutating, RequiresModuleId: true, Arguments: "moduleId"),

        new(AdminOperationNames.LogsTail, AdminOperationGroups.Logs,
            "Read the most recent server log lines (read-only, output is capped).",
            AdminOperationRisk.ReadOnly, Arguments: "lines, level"),

        new(AdminOperationNames.Version, AdminOperationGroups.System,
            "Report the DotNetCloud version, runtime, OS and database provider.",
            AdminOperationRisk.ReadOnly),

        new(AdminOperationNames.ServiceStatus, AdminOperationGroups.System,
            "Report whether the DotNetCloud server process is running, its listeners and health.",
            AdminOperationRisk.ReadOnly),

        new(AdminOperationNames.Status, AdminOperationGroups.System,
            "Report the overall server status with the installed module summary.",
            AdminOperationRisk.ReadOnly),

        new(AdminOperationNames.ComponentStatus, AdminOperationGroups.System,
            "Check one component's status (database, server, modules, signalr, grpc).",
            AdminOperationRisk.ReadOnly, RequiresComponent: true, Arguments: "component"),

        new(AdminOperationNames.ComponentRestart, AdminOperationGroups.System,
            "Explain how to restart one server component (mutating — requires user confirmation).",
            AdminOperationRisk.Mutating, RequiresComponent: true, Arguments: "component"),

        new(AdminOperationNames.DatastoreStatus, AdminOperationGroups.System,
            "List provisioned module data stores and their credential state.",
            AdminOperationRisk.ReadOnly),

        new(AdminOperationNames.DatastoreProvision, AdminOperationGroups.System,
            "Provision the schema and database principal for an isolated module (mutating — requires user confirmation).",
            AdminOperationRisk.Mutating, RequiresModuleId: true, Arguments: "moduleId"),

        new(AdminOperationNames.DatastoreRotate, AdminOperationGroups.System,
            "Rotate the module principal's password and re-encrypt its connection string (mutating — requires user confirmation).",
            AdminOperationRisk.Mutating, RequiresModuleId: true, Arguments: "moduleId"),

        new(AdminOperationNames.DefaultContentStatus, AdminOperationGroups.Maintenance,
            "Show the default user content template state and provisioning queue.",
            AdminOperationRisk.ReadOnly),

        new(AdminOperationNames.DefaultContentValidate, AdminOperationGroups.Maintenance,
            "Validate the default user content template directory.",
            AdminOperationRisk.ReadOnly),

        new(AdminOperationNames.DefaultContentReconcile, AdminOperationGroups.Maintenance,
            "Run a convergence pass for the default user content template (mutating — requires user confirmation).",
            AdminOperationRisk.Mutating),

        new(AdminOperationNames.DefaultContentSeedDefaults, AdminOperationGroups.Maintenance,
            "Add the stock folders to an empty default content template (mutating — requires user confirmation).",
            AdminOperationRisk.Mutating),

        new(AdminOperationNames.DefaultContentSyncSeed, AdminOperationGroups.Maintenance,
            "Copy the packaged seed tree into the default content template (mutating — requires user confirmation).",
            AdminOperationRisk.Mutating),

        new(AdminOperationNames.BackupManifest, AdminOperationGroups.Maintenance,
            "Report the last backup status and manifest summary.",
            AdminOperationRisk.ReadOnly),

        new(AdminOperationNames.BackupCreate, AdminOperationGroups.Maintenance,
            "Start a server-side backup to the configured backup directory (mutating — requires user confirmation).",
            AdminOperationRisk.Mutating)
    ];

    private static readonly Dictionary<string, AdminOperationDescriptor> ByName =
        All.ToDictionary(descriptor => descriptor.Name, StringComparer.Ordinal);

    /// <summary>Gets every allowlisted operation name.</summary>
    public static IReadOnlyCollection<string> Allowed { get; } =
        ByName.Keys.ToHashSet(StringComparer.Ordinal);

    /// <summary>Gets the operations that belong to one assistant tool group.</summary>
    /// <param name="group">One of the <see cref="AdminOperationGroups"/> names.</param>
    /// <returns>The group's operations in catalogue order.</returns>
    public static IReadOnlyList<AdminOperationDescriptor> GetGroup(string? group) =>
        string.IsNullOrWhiteSpace(group)
            ? []
            : All.Where(descriptor => string.Equals(descriptor.Group, group, StringComparison.Ordinal)).ToArray();

    /// <summary>Resolves one allowlisted operation descriptor.</summary>
    /// <param name="operation">The operation name.</param>
    /// <param name="descriptor">The descriptor when found.</param>
    /// <returns><see langword="true"/> when the operation is allowlisted.</returns>
    public static bool TryGet(string? operation, out AdminOperationDescriptor? descriptor)
    {
        descriptor = null;
        return !string.IsNullOrWhiteSpace(operation) && ByName.TryGetValue(operation, out descriptor);
    }

    /// <summary>Whether a component name is one of the allowlisted component names.</summary>
    /// <param name="component">The component name.</param>
    /// <returns><see langword="true"/> when the name is allowlisted (case-insensitive).</returns>
    public static bool IsComponentAllowed(string? component) =>
        !string.IsNullOrWhiteSpace(component)
        && AllowedComponents.Contains(component.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>Normalizes an allowlisted component name to lower case.</summary>
    /// <param name="component">The component name.</param>
    /// <returns>The normalized name, or the trimmed input when it is not allowlisted.</returns>
    public static string NormalizeComponent(string? component) =>
        string.IsNullOrWhiteSpace(component) ? string.Empty : component.Trim().ToLowerInvariant();
}
