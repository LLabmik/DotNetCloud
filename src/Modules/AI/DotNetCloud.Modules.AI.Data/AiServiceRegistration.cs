using DotNetCloud.Core.Capabilities;
using DotNetCloud.Modules.AI.Data.Services;
using DotNetCloud.Modules.AI.Data.Services.Tools;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Modules.AI.Data;

/// <summary>
/// Registers AI module services for dependency injection.
/// </summary>
public static class AiServiceRegistration
{
    /// <summary>
    /// Adds AI module services to the DI container.
    /// </summary>
    public static IServiceCollection AddAiServices(this IServiceCollection services, IConfiguration configuration)
    {
        // Register the FIFO completion queue so all callers (gRPC + REST) serialize
        // LLM inference through a single choke point — Ollama handles one request at a time.
        services.AddSingleton<IAiCompletionQueue, AiCompletionQueue>();

        // Register the LLM HTTP client with base address from configuration.
        // The base address set here is the startup default; the OllamaClient
        // uses IAiSettingsProvider at request time for dynamic reconfiguration.
        services.AddHttpClient<IOllamaClient, OllamaClient>((sp, client) =>
        {
            var baseUrl = configuration.GetValue<string>("AI:Ollama:BaseUrl") ?? "http://localhost:11434/";
            client.BaseAddress = new Uri(baseUrl);
            client.Timeout = TimeSpan.FromMinutes(5); // LLM responses can be slow
        });

        services.AddSingleton<AiCompactionTracker>();
        services.AddScoped<IAiContextManager, AiContextManager>();
        services.AddScoped<IAiAdminConfirmationService, AiAdminConfirmationService>();
        services.AddScoped<AiFileWriteService>();
        services.AddScoped<IAiFileWriteConfirmationService, AiFileWriteConfirmationService>();

        // Read-only file tools: only available in chat mode with files:read consent.
        services.AddScoped<IAiTool, FilesListTool>();
        services.AddScoped<IAiTool, FilesSearchTool>();
        services.AddScoped<IAiTool, FilesGetMetaTool>();
        services.AddScoped<IAiTool, FilesReadTool>();
        services.AddScoped<IAiTool, FilesReadDocumentTool>();
        services.AddScoped<IAiTool, FilesSheetTool>();
        services.AddScoped<IAiTool, FilesSearchContentTool>();
        services.AddScoped<IAiTool, FilesReadManyTool>();

        // File write tools: propose a write that only executes after the user confirms it
        // (chat mode, files:write consent, IFileWriter capability).
        services.AddScoped<IAiTool, FilesCreateTool>();
        services.AddScoped<IAiTool, FilesAppendTool>();
        services.AddScoped<IAiTool, FilesUpdateTool>();

        // Deterministic arithmetic tools: the model has no arithmetic unit, so every total comes
        // from a tool result (`calculate` for expressions, `table_sum` for tabular data).
        services.AddScoped<IAiTool, CalculateTool>();
        services.AddScoped<IAiTool, TableSumTool>();

        // Allowlisted administration tools: only available in admin mode to an administrator.
        // Domain-grouped tools keep the admin tool surface inside the schema cap; the operation
        // argument is validated against the shared operation catalogue.
        services.AddScoped<IAiTool, AiAdminModuleTool>();
        services.AddScoped<IAiTool, AiAdminLogsTool>();
        services.AddScoped<IAiTool, AiAdminSystemTool>();
        services.AddScoped<IAiTool, AiAdminMaintenanceTool>();
        services.AddScoped<IAiTool, AdminCliHelpTool>();

        services.AddScoped<IAiToolExecutor, AiToolExecutor>();
        services.AddScoped<IAiChatService, AiChatService>();

        return services;
    }
}
