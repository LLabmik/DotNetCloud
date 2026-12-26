using System.Text;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Capabilities;

namespace DotNetCloud.Modules.AI.Data.Services.Tools;

/// <summary>Shared limits, definitions and argument helpers for the AI administration tools.</summary>
internal static class AiAdminToolDefinitions
{
    /// <summary>Message shown when the caller lacks the Administrator role or admin mode.</summary>
    public const string AdminRequiredMessage =
        "Administration tools are available only to administrators in an admin-mode conversation.";

    /// <summary>Message shown when the core does not grant IAdminOperations to the module.</summary>
    public const string CapabilityNotGrantedMessage =
        "The assistant has not been granted the `IAdminOperations` capability. An administrator must "
        + "grant `IAdminOperations` to dotnetcloud.ai in Admin → Modules → AI Assistant → Capabilities "
        + "(Grant capability), then try again.";

    /// <summary>Message shown when an operation is refused by the allowlist or role check.</summary>
    public const string OperationRefusedMessage =
        "The administration operation was refused.";

    /// <summary>Message shown when a mutating operation waits for user confirmation.</summary>
    public const string ConfirmationRequiredMessage =
        "This mutating administration operation requires explicit user confirmation. " +
        "Do not assume it has run; ask the user to press Confirm or Decline in the chat UI.";

    /// <summary>Message shown when one user message reached the operation limit.</summary>
    public static readonly string BudgetExceededMessage =
        $"At most {AdminOperationLimits.MaxOperationsPerMessage} administration operations are allowed per user message. "
        + "Do not call the admin.* tools again in this message — answer the user with the results you already have.";

    /// <summary>
    /// Builds the message for a missing or unrecognised <c>operation</c> argument: names the argument,
    /// the operations the group allows and a concrete example call.
    /// </summary>
    /// <param name="group">The operation group the tool serves.</param>
    /// <returns>An error text the model can act on.</returns>
    public static string InvalidOperationMessage(string group)
    {
        var operations = AdminOperationCatalog.GetGroup(group);
        var names = string.Join(", ", operations.Select(op => op.Name));
        var example = operations.Count > 0 ? operations[0].Name : "status";
        return $"The {GroupToolName(group)} tool requires an \"operation\" argument — for example "
            + $"{{\"operation\":\"{example}\"}}. Allowed: {names}. Call admin.cli.help for the full list.";
    }

    /// <summary>Tool name of the administration discovery tool.</summary>
    public const string HelpToolName = "admin.cli.help";

    private const string LogLevels = """["Debug","Information","Warning","Error","Fatal"]""";

    private static readonly string[] Components = [.. AdminOperationCatalog.AllowedComponents];

    /// <summary>Gets the tool name for one operation group.</summary>
    /// <param name="group">One of the <see cref="AdminOperationGroups"/> names.</param>
    /// <returns>The tool name (<c>admin.&lt;group&gt;</c>).</returns>
    public static string GroupToolName(string group) => "admin." + group;

    /// <summary>Gets the tool definition for one administration group.</summary>
    /// <param name="group">One of the <see cref="AdminOperationGroups"/> names.</param>
    /// <returns>The definition advertised to the model in admin mode.</returns>
    public static LlmToolDefinition GetGroupDefinition(string group) => group switch
    {
        AdminOperationGroups.Module => GroupDefinition(
            group,
            "Inspect and control installed DotNetCloud modules. Mutating operations are proposed for user confirmation.",
            includeComponent: false),
        AdminOperationGroups.Logs => new LlmToolDefinition
        {
            Name = GroupToolName(AdminOperationGroups.Logs),
            Description = "Read the most recent server log lines (read-only, output is capped).",
            ParametersJson =
                $$$"""
                {"type":"object","properties":{"lines":{"type":"integer","minimum":1,"maximum":500,"description":"Number of trailing lines to return (default 50)."},"level":{"type":"string","enum":{{{LogLevels}}},"description":"Optional minimum log level filter."}},"additionalProperties":false}
                """
        },
        AdminOperationGroups.System => GroupDefinition(
            group,
            "Report version, service, component and module data-store status; mutate component/data-store state only with user confirmation.",
            includeComponent: true),
        AdminOperationGroups.Maintenance => GroupDefinition(
            group,
            "Default user content template maintenance and backups; mutating operations are proposed for user confirmation.",
            includeComponent: false),
        _ => throw new ArgumentOutOfRangeException(nameof(group), group, "Unsupported administration tool group.")
    };

    /// <summary>Gets the definition of the administration discovery tool.</summary>
    /// <returns>The definition advertised to the model in admin mode.</returns>
    public static LlmToolDefinition GetHelpDefinition() => new()
    {
        Name = HelpToolName,
        Description = "List the allowlisted administration operations with their arguments and risk tier (read-only).",
        ParametersJson =
            """
            {"type":"object","properties":{"category":{"type":"string","enum":["module","logs","system","maintenance"],"description":"Optional group filter."}},"additionalProperties":false}
            """
    };

    private static LlmToolDefinition GroupDefinition(string group, string description, bool includeComponent)
    {
        var operations = AdminOperationCatalog.GetGroup(group);
        var enumJson = string.Join(",", operations.Select(op => $"\"{op.Name}\""));
        var properties = new StringBuilder();
        properties.Append("\"operation\":{\"type\":\"string\",\"enum\":[")
            .Append(enumJson)
            .Append("],\"description\":\"Operation to run.\"}");

        if (operations.Any(op => op.RequiresModuleId))
        {
            properties.Append(",\"moduleId\":{\"type\":\"string\",\"description\":\"Installed module id (for example dotnetcloud.files) for operations that act on one module.\"}");
        }

        if (includeComponent)
        {
            var componentEnum = string.Join(",", Components.Select(component => $"\"{component}\""));
            properties.Append(",\"component\":{\"type\":\"string\",\"enum\":[")
                .Append(componentEnum)
                .Append("],\"description\":\"Component for component.status / component.restart.\"}");
        }

        return new LlmToolDefinition
        {
            Name = GroupToolName(group),
            Description = description,
            ParametersJson =
                $$$"""{"type":"object","properties":{{{properties}}},"required":["operation"],"additionalProperties":false}"""
        };
    }

    /// <summary>Builds the discovery text for <c>admin.cli.help</c> from the operation catalogue.</summary>
    /// <param name="category">Optional group filter.</param>
    /// <returns>One line per allowlisted operation: name — risk — summary — arguments.</returns>
    public static string BuildHelpText(string? category)
    {
        var groups = string.IsNullOrWhiteSpace(category)
            ? AdminOperationGroups.All
            : AdminOperationGroups.All
                .Where(group => string.Equals(group, category.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToArray();

        if (groups.Count == 0)
        {
            return $"Unknown category '{category}'. Categories: {string.Join(", ", AdminOperationGroups.All)}.";
        }

        var builder = new StringBuilder();
        builder.AppendLine("Allowlisted administration operations (run them through the matching admin.<group> tool).");
        builder.AppendLine("ReadOnly runs directly; Mutating is proposed for user confirmation; no destructive operation is offered.");
        foreach (var group in groups)
        {
            builder.AppendLine();
            builder.Append("[").Append(group).Append("] tool ").AppendLine(GroupToolName(group));
            foreach (var descriptor in AdminOperationCatalog.GetGroup(group))
            {
                builder.Append("  ").Append(descriptor.Name)
                    .Append(" — ").Append(descriptor.Risk)
                    .Append(" — ").Append(descriptor.Summary);
                if (!string.IsNullOrWhiteSpace(descriptor.Arguments))
                {
                    builder.Append(" (arguments: ").Append(descriptor.Arguments).Append(')');
                }

                builder.AppendLine();
            }
        }

        return builder.ToString().TrimEnd();
    }

    /// <summary>Builds a short human-readable summary for a confirmation prompt.</summary>
    /// <param name="descriptor">The operation descriptor.</param>
    /// <param name="moduleId">Optional module id.</param>
    /// <param name="component">Optional component name.</param>
    /// <returns>The summary.</returns>
    public static string Describe(AdminOperationDescriptor descriptor, string? moduleId, string? component)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        return descriptor.Name switch
        {
            AdminOperationNames.ModuleStart => $"Start module '{moduleId}'",
            AdminOperationNames.ModuleStop => $"Stop module '{moduleId}'",
            AdminOperationNames.ModuleRestart => $"Restart module '{moduleId}'",
            AdminOperationNames.ModuleRollback => $"Roll back module '{moduleId}'",
            AdminOperationNames.ComponentRestart => $"Restart component '{component}'",
            AdminOperationNames.DatastoreProvision => $"Provision the data store for module '{moduleId}'",
            AdminOperationNames.DatastoreRotate => $"Rotate the data-store credentials for module '{moduleId}'",
            AdminOperationNames.DefaultContentReconcile => "Run an additive default-content convergence pass",
            AdminOperationNames.DefaultContentSeedDefaults => "Create the stock default-content folders",
            AdminOperationNames.DefaultContentSyncSeed => "Copy the packaged seed tree into the default-content template",
            AdminOperationNames.BackupCreate => "Start a background backup of DotNetCloud",
            _ => descriptor.Name
        };
    }
}
