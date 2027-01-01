using DotNetCloud.Modules.AI.Data.Services;
using DotNetCloud.Modules.AI.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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

        // Deterministic tools: registered as IAiTool, resolved per request by the registry
        // (availability is checked for the acting user and conversation mode, never cached).
        services.AddScoped<IAiTool, CalculateTool>();
        services.AddScoped<IAiTool, FilesListTool>();
        services.AddScoped<IAiTool, FilesSearchTool>();
        services.AddScoped<IAiTool, FilesGetMetaTool>();
        services.AddScoped<IAiTool, FilesReadTool>();
        services.AddScoped<IAiTool, TableSumTool>();
        services.AddScoped<IAiTool, AdminOperationsTool>();
        services.AddScoped<IAiToolRegistry, AiToolRegistry>();
        services.AddScoped<IAiToolExecutor, AiToolExecutor>();

        services.AddScoped<IAiChatService, AiChatService>();

        return services;
    }
}
