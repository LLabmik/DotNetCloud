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
        "The assistant has not been granted the IAdminOperations capability.";

    /// <summary>Message shown when an operation is refused by the allowlist or role check.</summary>
    public const string OperationRefusedMessage =
        "The administration operation was refused.";

    /// <summary>Message shown when a mutating operation waits for user confirmation.</summary>
    public const string ConfirmationRequiredMessage =
        "This mutating administration operation requires explicit user confirmation. " +
        "Do not assume it has run; ask the user to press Confirm or Decline in the chat UI.";

    /// <summary>Message shown when one user message reached the operation limit.</summary>
    public static readonly string BudgetExceededMessage =
        $"At most {AdminOperationLimits.MaxOperationsPerMessage} administration operations are allowed per user message.";

    private const string ModuleIdSchema =
        """
        {"type":"object","properties":{"moduleId":{"type":"string","description":"Installed module id, for example dotnetcloud.files."}},"required":["moduleId"],"additionalProperties":false}
        """;

    private const string NoArgumentsSchema =
        """{"type":"object","properties":{},"additionalProperties":false}""";

    private const string LogsSchema =
        """
        {"type":"object","properties":{"lines":{"type":"integer","minimum":1,"maximum":500,"description":"Number of trailing lines to return (default 50)."},"level":{"type":"string","enum":["Debug","Information","Warning","Error","Fatal"],"description":"Optional minimum log level filter."}},"additionalProperties":false}
        """;

    /// <summary>Gets the tool definition for an allowlisted operation.</summary>
    /// <param name="operation">One of <see cref="AdminOperationNames"/>.</param>
    /// <returns>The definition advertised to the model.</returns>
    public static LlmToolDefinition GetDefinition(string operation) => operation switch
    {
        AdminOperationNames.ModuleList => new LlmToolDefinition
        {
            Name = "admin.module.list",
            Description = "List installed DotNetCloud modules with version, status, trust tier and capability count.",
            ParametersJson = NoArgumentsSchema
        },
        AdminOperationNames.ModuleInfo => new LlmToolDefinition
        {
            Name = "admin.module.info",
            Description = "Show one installed DotNetCloud module's record, manifest and install receipt summary.",
            ParametersJson = ModuleIdSchema
        },
        AdminOperationNames.ModuleVerify => new LlmToolDefinition
        {
            Name = "admin.module.verify",
            Description = "Verify one installed module's manifest and entry point against its install receipt.",
            ParametersJson = ModuleIdSchema
        },
        AdminOperationNames.ModuleStart => new LlmToolDefinition
        {
            Name = "admin.module.start",
            Description = "Propose starting an installed module. The user must confirm before it runs.",
            ParametersJson = ModuleIdSchema
        },
        AdminOperationNames.ModuleStop => new LlmToolDefinition
        {
            Name = "admin.module.stop",
            Description = "Propose stopping an installed module. The user must confirm before it runs.",
            ParametersJson = ModuleIdSchema
        },
        AdminOperationNames.ModuleRestart => new LlmToolDefinition
        {
            Name = "admin.module.restart",
            Description = "Propose restarting an installed module. The user must confirm before it runs.",
            ParametersJson = ModuleIdSchema
        },
        AdminOperationNames.ModuleRollback => new LlmToolDefinition
        {
            Name = "admin.module.rollback",
            Description = "Propose rolling an installed module back to its previous version. The user must confirm before it runs.",
            ParametersJson = ModuleIdSchema
        },
        AdminOperationNames.LogsTail => new LlmToolDefinition
        {
            Name = "admin.logs.tail",
            Description = "Read the most recent server log lines (read-only, output is capped).",
            ParametersJson = LogsSchema
        },
        AdminOperationNames.Version => new LlmToolDefinition
        {
            Name = "admin.version",
            Description = "Report the DotNetCloud version, runtime, OS and database provider.",
            ParametersJson = NoArgumentsSchema
        },
        AdminOperationNames.ServiceStatus => new LlmToolDefinition
        {
            Name = "admin.service.status",
            Description = "Report whether the DotNetCloud server process is running, its listeners and health.",
            ParametersJson = NoArgumentsSchema
        },
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "Unsupported administration tool.")
    };

    /// <summary>Builds a short human-readable summary for a confirmation prompt.</summary>
    /// <param name="operation">The allowlisted operation.</param>
    /// <param name="moduleId">Optional module id.</param>
    /// <returns>The summary.</returns>
    public static string Describe(string operation, string? moduleId) => operation switch
    {
        AdminOperationNames.ModuleStart => $"Start module '{moduleId}'",
        AdminOperationNames.ModuleStop => $"Stop module '{moduleId}'",
        AdminOperationNames.ModuleRestart => $"Restart module '{moduleId}'",
        AdminOperationNames.ModuleRollback => $"Roll back module '{moduleId}'",
        _ => operation
    };
}
