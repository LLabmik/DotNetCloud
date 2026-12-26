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
    private static readonly string[] ReadOnlyAdminOperations =
    [
        AdminOperationNames.ModuleList,
        AdminOperationNames.ModuleInfo,
        AdminOperationNames.ModuleVerify,
        AdminOperationNames.LogsTail,
        AdminOperationNames.Version,
        AdminOperationNames.ServiceStatus
    ];

    private static readonly string[] MutatingAdminOperations =
    [
        AdminOperationNames.ModuleStart,
        AdminOperationNames.ModuleStop,
        AdminOperationNames.ModuleRestart,
        AdminOperationNames.ModuleRollback
    ];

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

        // Read-only file tools: only available in chat mode with files:read consent.
        services.AddScoped<IAiTool, FilesListTool>();
        services.AddScoped<IAiTool, FilesSearchTool>();
        services.AddScoped<IAiTool, FilesGetMetaTool>();
        services.AddScoped<IAiTool, FilesReadTool>();

        // Allowlisted administration tools: only available in admin mode to an administrator.
        foreach (var operation in ReadOnlyAdminOperations)
        {
            services.AddScoped<IAiTool>(sp => new AiAdminReadTool(
                operation,
                sp.GetRequiredService<IDncModuleApi>(),
                sp.GetRequiredService<ILogger<AiAdminReadTool>>()));
        }

        foreach (var operation in MutatingAdminOperations)
        {
            services.AddScoped<IAiTool>(sp => new AiAdminMutatingTool(
                operation,
                sp.GetRequiredService<IDncModuleApi>(),
                sp.GetRequiredService<IAiAdminConfirmationService>(),
                sp.GetRequiredService<ILogger<AiAdminMutatingTool>>()));
        }

        services.AddScoped<IAiToolExecutor, AiToolExecutor>();
        services.AddScoped<IAiChatService, AiChatService>();

        return services;
    }
}
