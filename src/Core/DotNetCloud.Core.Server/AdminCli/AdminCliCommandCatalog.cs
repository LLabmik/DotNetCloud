namespace DotNetCloud.Core.Server.AdminCli;

/// <summary>Risk classification of an Admin CLI command.</summary>
public enum AdminCliCommandRisk
{
    /// <summary>Inspects state only.</summary>
    ReadOnly,

    /// <summary>Changes state but is reversible / expected during normal administration.</summary>
    Mutating,

    /// <summary>Irreversible or potentially data-destroying; requires a confirmation token.</summary>
    Destructive
}

/// <summary>An option accepted by a catalog command.</summary>
/// <param name="Names">Accepted names including aliases (e.g. <c>--yes</c>, <c>-y</c>).</param>
/// <param name="Description">Help description.</param>
/// <param name="TakesValue">Whether a value token follows / can use <c>=value</c>.</param>
/// <param name="IsPath">Whether the value is a filesystem path restricted to allowed roots.</param>
/// <param name="AllowedValues">Optional closed set of allowed values (case-insensitive).</param>
public sealed record AdminCliOptionSpec(
    string[] Names,
    string Description,
    bool TakesValue = false,
    bool IsPath = false,
    string[]? AllowedValues = null)
{
    /// <summary>Display form of the option names.</summary>
    public string Display => string.Join(", ", Names);
}

/// <summary>A positional argument accepted by a catalog command.</summary>
/// <param name="Name">Argument name.</param>
/// <param name="Description">Help description.</param>
/// <param name="Required">Whether the argument must be supplied.</param>
/// <param name="IsPath">Whether the value is a filesystem path restricted to allowed roots.</param>
/// <param name="AllowedValues">Optional closed set of allowed values (case-insensitive).</param>
public sealed record AdminCliArgumentSpec(
    string Name,
    string Description,
    bool Required = false,
    bool IsPath = false,
    string[]? AllowedValues = null);

/// <summary>A single allowed Admin CLI command.</summary>
public sealed record AdminCliCommandDefinition(
    string[] Tokens,
    string Category,
    string Description,
    string Usage,
    AdminCliCommandRisk Risk,
    AdminCliOptionSpec[] Options,
    AdminCliArgumentSpec[] Arguments,
    bool Interactive = false,
    string[]? Examples = null)
{
    /// <summary>Space-separated command path (without the <c>dotnetcloud</c> prefix).</summary>
    public string Path => string.Join(' ', Tokens);
}

/// <summary>
/// Static allowlist of commands exposed by the Admin CLI web console.
/// Mirrors the real <c>dotnetcloud</c> CLI command tree; root/service/dev commands are excluded.
/// </summary>
public static class AdminCliCommandCatalog
{
    private static readonly AdminCliOptionSpec[] NoOptions = [];

    /// <summary>Gets every built-in catalog command.</summary>
    public static IReadOnlyList<AdminCliCommandDefinition> All { get; } = Build();

    /// <summary>
    /// Finds the longest catalog command whose token prefix matches the supplied tokens.
    /// </summary>
    public static bool TryMatch(
        IReadOnlyList<string> tokens,
        out AdminCliCommandDefinition? definition,
        out int matchedTokenCount,
        out string? error)
    {
        definition = null;
        matchedTokenCount = 0;
        error = null;

        if (tokens.Count == 0)
        {
            error = "No command supplied.";
            return false;
        }

        foreach (var candidate in All)
        {
            if (candidate.Tokens.Length > tokens.Count)
            {
                continue;
            }

            var matches = true;
            for (var i = 0; i < candidate.Tokens.Length; i++)
            {
                if (!string.Equals(candidate.Tokens[i], tokens[i], StringComparison.OrdinalIgnoreCase))
                {
                    matches = false;
                    break;
                }
            }

            if (matches && candidate.Tokens.Length > matchedTokenCount)
            {
                definition = candidate;
                matchedTokenCount = candidate.Tokens.Length;
            }
        }

        if (definition is null)
        {
            error = $"Unknown command '{tokens[0]}'. Type help to list available commands.";
            return false;
        }

        return true;
    }

    private static IReadOnlyList<AdminCliCommandDefinition> Build()
    {
        static AdminCliOptionSpec Opt(string names, string desc, bool value = false, bool isPath = false, string[]? allowed = null) =>
            new(names.Split(' ', StringSplitOptions.RemoveEmptyEntries), desc, value, isPath, allowed);

        static AdminCliArgumentSpec Arg(string name, string desc, bool required = false, bool isPath = false, string[]? allowed = null) =>
            new(name, desc, required, isPath, allowed);

        return new[]
        {
            new AdminCliCommandDefinition(
                ["version"], "System", "Show DotNetCloud version information.",
                "version", AdminCliCommandRisk.ReadOnly, NoOptions, [], Examples: ["version"]),

            new AdminCliCommandDefinition(
                ["status"], "System", "Show service and module status.",
                "status", AdminCliCommandRisk.ReadOnly, NoOptions, [], Examples: ["status"]),

            new AdminCliCommandDefinition(
                ["logs"], "Diagnostics", "View DotNetCloud logs (optionally filtered to a module).",
                "logs [module] [--level <level>] [--tail <n>] [--follow]", AdminCliCommandRisk.ReadOnly,
                [
                    Opt("--level", "Minimum log level filter (e.g. Debug, Information, Warning, Error).", value: true),
                    Opt("--tail", "Number of most recent lines to show.", value: true),
                    Opt("--follow -f", "Keep streaming new log lines until cancelled.")
                ],
                [Arg("module", "Optional module ID filter.")],
                Interactive: true,
                Examples: ["logs --tail 100", "logs dotnetcloud.files --follow"]),

            new AdminCliCommandDefinition(
                ["module", "list"], "Modules", "List all installed modules.",
                "module list", AdminCliCommandRisk.ReadOnly, NoOptions, [], Examples: ["module list"]),

            new AdminCliCommandDefinition(
                ["module", "info"], "Modules", "Show an installed module's manifest, tier and identity.",
                "module info <module>", AdminCliCommandRisk.ReadOnly, NoOptions,
                [Arg("module", "Module ID.", required: true)], Examples: ["module info dotnetcloud.files"]),

            new AdminCliCommandDefinition(
                ["module", "verify"], "Modules", "Verify a package's integrity, signature and manifest.",
                "module verify <package> [--signature <sig>] [--key <file>] [--key-file <file>] [--allow-unverified]",
                AdminCliCommandRisk.ReadOnly,
                [
                    Opt("--signature", "Detached signature file (default: <package>.sig).", value: true, isPath: true),
                    Opt("--key", "Trusted public key file (repeatable).", value: true, isPath: true),
                    Opt("--key-file", "Trusted key-pair file whose public key is trusted (repeatable).", value: true, isPath: true),
                    Opt("--allow-unverified", "Accept an unsigned package (sideload only).")
                ],
                [Arg("package", "The .dncpkg package to verify.", required: true, isPath: true)],
                Examples: ["module verify /var/lib/dotnetcloud/backups/example.dncpkg"]),

            new AdminCliCommandDefinition(
                ["module", "start"], "Modules", "Start a specific module.", "module start <module>",
                AdminCliCommandRisk.Mutating, NoOptions, [Arg("module", "Module ID.", required: true)],
                Interactive: true, Examples: ["module start dotnetcloud.files"]),

            new AdminCliCommandDefinition(
                ["module", "stop"], "Modules", "Stop a specific module.", "module stop <module>",
                AdminCliCommandRisk.Mutating, NoOptions, [Arg("module", "Module ID.", required: true)],
                Interactive: true, Examples: ["module stop dotnetcloud.files"]),

            new AdminCliCommandDefinition(
                ["module", "restart"], "Modules", "Restart a specific module.", "module restart <module>",
                AdminCliCommandRisk.Mutating, NoOptions, [Arg("module", "Module ID.", required: true)],
                Interactive: true, Examples: ["module restart dotnetcloud.files"]),

            new AdminCliCommandDefinition(
                ["module", "install"], "Modules", "Install a module from a package, a feed, the store, or the disk.",
                "module install [<module>] [--file <pkg>] [--from-feed <dir>] [--from-store] [--version <v>] [--allow-unverified] [--yes]",
                AdminCliCommandRisk.Mutating,
                [
                    Opt("--file", "Install a signed .dncpkg package file.", value: true, isPath: true),
                    Opt("--from-feed", "Install a module from a local feed directory.", value: true, isPath: true),
                    Opt("--from-store", "Install from the configured store source."),
                    Opt("--version", "Version to install from the feed or store.", value: true),
                    Opt("--allow-unverified", "Allow unsigned or untrusted packages (audited)."),
                    Opt("--yes -y", "Skip the interactive review confirmation.")
                ],
                [Arg("module", "Optional module ID.")],
                Interactive: true,
                Examples: ["module install dotnetcloud.photos --from-store", "module install dotnetcloud.photos --file /var/lib/dotnetcloud/backups/dotnetcloud.photos-2.0.1.dncpkg"]),

            new AdminCliCommandDefinition(
                ["module", "rollback"], "Modules", "Restore the previous version retained by the last install.",
                "module rollback <module>", AdminCliCommandRisk.Mutating, NoOptions,
                [Arg("module", "Module ID.", required: true)], Interactive: true),

            new AdminCliCommandDefinition(
                ["module", "uninstall"], "Modules", "Uninstall a module, optionally destroying its data.",
                "module uninstall <module> [--destroy-data] [--keep-files]", AdminCliCommandRisk.Destructive,
                [
                    Opt("--destroy-data", "Destroy the module's data when uninstalling."),
                    Opt("--keep-files", "Keep the module binaries on disk.")
                ],
                [Arg("module", "Module ID.", required: true)],
                Interactive: true,
                Examples: ["module uninstall dotnetcloud.example"]),

            new AdminCliCommandDefinition(
                ["component", "status"], "System", "Check component status.", "component status <component>",
                AdminCliCommandRisk.ReadOnly, NoOptions, [Arg("component", "Component name.", required: true)]),

            new AdminCliCommandDefinition(
                ["component", "restart"], "System", "Restart a component.", "component restart <component>",
                AdminCliCommandRisk.Mutating, NoOptions, [Arg("component", "Component name.", required: true)],
                Interactive: true),

            new AdminCliCommandDefinition(
                ["data-store", "status"], "Maintenance", "Show provisioned module data stores and their credentials state.",
                "data-store status", AdminCliCommandRisk.ReadOnly, NoOptions, []),

            new AdminCliCommandDefinition(
                ["data-store", "provision"], "Maintenance", "Provision the schema and database principal for an isolated module.",
                "data-store provision <module>", AdminCliCommandRisk.Mutating, NoOptions,
                [Arg("module", "Module ID.", required: true)], Interactive: true),

            new AdminCliCommandDefinition(
                ["data-store", "rotate"], "Maintenance", "Rotate the module principal's password and re-encrypt the connection string.",
                "data-store rotate <module>", AdminCliCommandRisk.Mutating, NoOptions,
                [Arg("module", "Module ID.", required: true)], Interactive: true),

            new AdminCliCommandDefinition(
                ["data-store", "destroy"], "Maintenance", "Drop the module schema and principal (irreversible).",
                "data-store destroy <module> [--yes]", AdminCliCommandRisk.Destructive,
                [Opt("--yes", "Skip the interactive confirmation.")],
                [Arg("module", "Module ID.", required: true)], Interactive: true),

            new AdminCliCommandDefinition(
                ["files", "default-content", "status"], "Data & Files", "Show the effective template state and provisioning queue.",
                "files default-content status", AdminCliCommandRisk.ReadOnly, NoOptions, []),

            new AdminCliCommandDefinition(
                ["files", "default-content", "validate"], "Data & Files", "Validate the template directory.",
                "files default-content validate", AdminCliCommandRisk.ReadOnly, NoOptions, []),

            new AdminCliCommandDefinition(
                ["files", "default-content", "reconcile"], "Data & Files", "Run a convergence pass for the default user content template.",
                "files default-content reconcile [--all] [--user <name>] [--dry-run] [--publish-updates] [--overwrite-modified] [--confirm-deletions] [--confirm-overwrites] [--wait]",
                AdminCliCommandRisk.Mutating,
                [
                    Opt("--dry-run", "Preview without writing anything."),
                    Opt("--all", "Reconcile every user."),
                    Opt("--user", "Username to reconcile.", value: true),
                    Opt("--publish-updates", "Replace unmodified copies of edited template files."),
                    Opt("--overwrite-modified", "Replace user-modified copies."),
                    Opt("--confirm-deletions", "Allow permanent deletion of copies of removed template items."),
                    Opt("--confirm-overwrites", "Acknowledge overwriting user changes."),
                    Opt("--wait", "Wait for the pass to finish.")
                ],
                [], Interactive: true),

            new AdminCliCommandDefinition(
                ["files", "default-content", "seed-defaults"], "Data & Files", "Add the stock folders to an empty template (additive only).",
                "files default-content seed-defaults", AdminCliCommandRisk.Mutating, NoOptions, []),

            new AdminCliCommandDefinition(
                ["files", "default-content", "sync-seed"], "Data & Files", "Copy the packaged seed tree into the template (additive only).",
                "files default-content sync-seed", AdminCliCommandRisk.Mutating, NoOptions, []),

            new AdminCliCommandDefinition(
                ["files", "default-content", "export"], "Data & Files", "Export the default content template as a ZIP archive.",
                "files default-content export <path>", AdminCliCommandRisk.ReadOnly, NoOptions,
                [Arg("path", "Destination ZIP path.", required: true, isPath: true)]),

            new AdminCliCommandDefinition(
                ["files", "default-content", "import"], "Data & Files", "Import a validated ZIP into the default content template.",
                "files default-content import <path> [--merge] [--replace] [--overwrite] [--force] [--dry-run]",
                AdminCliCommandRisk.Mutating,
                [
                    Opt("--merge", "Add missing entries; skip existing."),
                    Opt("--replace", "Replace the whole template (requires --force)."),
                    Opt("--overwrite", "With --merge, replace files whose path exists."),
                    Opt("--force", "Required with --replace; keeps a dated backup."),
                    Opt("--dry-run", "Validate and report; write nothing.")
                ],
                [Arg("path", "Source ZIP path.", required: true, isPath: true)]),

            new AdminCliCommandDefinition(
                ["backup"], "Maintenance", "Create a complete backup of DotNetCloud (data, database and system configuration).",
                "backup [--output <path>] [--db-dump] [--no-db-dump] [--no-manifest] [--no-system] [--compression <mode>] [--mode <zip|mirror>] [--split-size <size>]",
                AdminCliCommandRisk.Mutating,
                [
                    Opt("--output -o", "Output path for the backup file.", value: true, isPath: true),
                    Opt("--db-dump", "Include a database dump (default: on)."),
                    Opt("--no-db-dump", "Skip the database dump."),
                    Opt("--server -s", "Trigger the backup via the server API at this URL.", value: true),
                    Opt("--no-manifest", "Skip the storage manifest."),
                    Opt("--no-system", "Skip system configuration files."),
                    Opt("--compression", "Compression: optimal, fastest or store.", value: true, allowed: ["optimal", "fastest", "store"]),
                    Opt("--mode", "Backup mode: zip or mirror.", value: true, allowed: ["zip", "mirror"]),
                    Opt("--split-size", "Split the archive into parts of at most this size.", value: true)
                ],
                [], Interactive: true, Examples: ["backup", "backup --output /var/lib/dotnetcloud/backups/manual.zip"]),

            new AdminCliCommandDefinition(
                ["backup", "manifest"], "Maintenance", "Write a tab-separated index of every stored blob.",
                "backup manifest [--output <path>] [--no-chunks] [--storage-root <path>]",
                AdminCliCommandRisk.ReadOnly,
                [
                    Opt("--output -o", "Output file path.", value: true, isPath: true),
                    Opt("--no-chunks", "Omit chunk lists from the manifest."),
                    Opt("--storage-root", "Storage root to describe.", value: true, isPath: true)
                ],
                []),

            new AdminCliCommandDefinition(
                ["backup", "restore"], "Maintenance", "Restore a DotNetCloud backup (database, data and system configuration).",
                RestoreUsage("backup restore"), AdminCliCommandRisk.Destructive, RestoreOptions(), RestoreArguments(),
                Interactive: true),

            new AdminCliCommandDefinition(
                ["restore"], "Maintenance", "Restore a DotNetCloud backup (database, data and system configuration).",
                RestoreUsage("restore"), AdminCliCommandRisk.Destructive, RestoreOptions(), RestoreArguments(),
                Interactive: true),

            new AdminCliCommandDefinition(
                ["migrate"], "Maintenance", "Apply pending database schema changes.",
                "migrate", AdminCliCommandRisk.Mutating, NoOptions, [], Interactive: true)
        };
    }

    private static string RestoreUsage(string prefix) =>
        $"{prefix} <file> [--yes] [--skip-database] [--replace-database] [--skip-system] [--skip-service] [--data-dir <path>] [--no-health-wait] [--snapshot <name>] [--verify-parts]";

    private static AdminCliArgumentSpec[] RestoreArguments() =>
        [new AdminCliArgumentSpec("file", "Path to the backup file to restore.", Required: true, IsPath: true)];

    private static AdminCliOptionSpec[] RestoreOptions() =>
    [
        new(["--yes", "-y"], "Do not prompt for confirmation.", TakesValue: false),
        new(["--skip-database"], "Do not restore the database.", TakesValue: false),
        new(["--replace-database"], "Drop the existing database before restoring.", TakesValue: false),
        new(["--skip-system"], "Do not restore configuration files, certificates, env or the service unit.", TakesValue: false),
        new(["--skip-service"], "Do not stop or start the DotNetCloud service.", TakesValue: false),
        new(["--data-dir"], "Destination data directory.", TakesValue: true, IsPath: true),
        new(["--no-health-wait"], "Do not wait for the health endpoint after starting the service.", TakesValue: false),
        new(["--snapshot"], "Snapshot name to restore when the path is a mirror backup root.", TakesValue: true),
        new(["--verify-parts"], "Verify the SHA-256 of every part in a split backup set.", TakesValue: false)
    ];
}
