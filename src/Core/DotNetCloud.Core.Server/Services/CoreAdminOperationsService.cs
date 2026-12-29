using System.Reflection;
using DotNetCloud.Admin.Operations;
using DotNetCloud.Core;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.Store;
using DotNetCloud.Core.Modules.Supervisor;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Server.Services;

/// <summary>
/// Core-side implementation of <see cref="IAdminOperations"/>: checks the acting user's
/// current Administrator role for every call, executes the allowlisted operation through the
/// shared <see cref="AdminOperationsService"/>, and writes one audit row per call (including
/// refusals).
/// </summary>
internal sealed class CoreAdminOperationsService : IAdminOperations
{
    private const string AuditModuleId = "dotnetcloud.core";
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _configuration;
    private readonly ILogger<CoreAdminOperationsService> _logger;

    /// <summary>Initializes a new <see cref="CoreAdminOperationsService"/>.</summary>
    /// <param name="scopeFactory">Scope factory for scoped database and audit services.</param>
    /// <param name="configuration">Core configuration for runtime paths, ports and version.</param>
    /// <param name="logger">Logger.</param>
    public CoreAdminOperationsService(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        ILogger<CoreAdminOperationsService> logger)
    {
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(logger);

        _scopeFactory = scopeFactory;
        _configuration = configuration;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<AdminOperationResult> ExecuteAsync(
        Guid actingUserId,
        AdminOperationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var operation = request.Operation ?? string.Empty;

        if (actingUserId == Guid.Empty)
        {
            var anonymous = AdminOperationResult.Denied(
                operation,
                AdminOperationStatus.Forbidden,
                "The Administrator role is required.");
            await AuditAsync(null, [], request, anonymous, CancellationToken.None);
            return anonymous;
        }

        IReadOnlyList<string> roles = [];
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.FindByIdAsync(actingUserId.ToString());

            if (user is null || !user.IsActive)
            {
                var inactive = AdminOperationResult.Denied(
                    operation,
                    AdminOperationStatus.Forbidden,
                    "The Administrator role is required.");
                await AuditAsync(actingUserId, [], request, inactive, CancellationToken.None);
                return inactive;
            }

            roles = [.. await userManager.GetRolesAsync(user)];
            if (!roles.Contains(SystemRoleNames.Administrator, StringComparer.OrdinalIgnoreCase))
            {
                var forbidden = AdminOperationResult.Denied(
                    operation,
                    AdminOperationStatus.Forbidden,
                    "The Administrator role is required.");
                await AuditAsync(actingUserId, roles, request, forbidden, CancellationToken.None);
                return forbidden;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // An identity-store failure must fail closed and still be audited.
            _logger.LogWarning(
                "Administration role check failed in the core host ({ExceptionType})",
                ex.GetType().Name);
            var denied = AdminOperationResult.Denied(
                operation,
                AdminOperationStatus.Forbidden,
                "The Administrator role is required.");
            await AuditAsync(actingUserId, [], request, denied, CancellationToken.None);
            return denied;
        }

        AdminOperationResult result;
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var services = scope.ServiceProvider;

            if (CoreAdminExtendedOperations.Handles(operation))
            {
                var caller = new CallerContext(actingUserId, roles, CallerType.User);
                result = await CoreAdminExtendedOperations.ExecuteAsync(
                    services, caller, request, cancellationToken);
            }
            else
            {
                var dbContext = services.GetRequiredService<CoreDbContext>();
                var supervisor = services.GetService<IProcessSupervisor>();
                var installer = services.GetService<IModulePackageInstaller>();
                var store = services.GetService<IModuleStoreService>();
                var adminLogger = services.GetService<ILogger<AdminOperationsService>>();
                var options = BuildOptions(services);

                var service = new AdminOperationsService(
                    dbContext,
                    options,
                    supervisor,
                    installer,
                    store,
                    TimeProvider.System,
                    adminLogger);

                result = await service.ExecuteAsync(request, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            var cancelled = AdminOperationResult.Failure(
                operation,
                AdminOperationStatus.Failed,
                "The administration operation was cancelled.");
            await AuditAsync(actingUserId, roles, request, cancelled, CancellationToken.None);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "Administration operation {Operation} failed in the core host with {ExceptionType}",
                LogSanitizer.Sanitize(AdminOperationsCatalog.Allowed.Contains(operation) ? operation : "(unknown)"),
                ex.GetType().Name);

            result = AdminOperationResult.Failure(
                operation,
                AdminOperationStatus.Failed,
                "The administration operation failed.");
        }

        // A disconnect after the mutation must not drop the audit row.
        await AuditAsync(actingUserId, roles, request, result, CancellationToken.None);
        return result;
    }

    private AdminOperationsOptions BuildOptions(IServiceProvider services)
    {
        var environment = services.GetService<IHostEnvironment>();
        var contentRoot = environment?.ContentRootPath ?? AppContext.BaseDirectory;

        var configuredModules = _configuration["ProcessSupervisor:ModulesDirectory"];
        var modulesDirectory = string.IsNullOrWhiteSpace(configuredModules)
            ? AdminOperationsOptions.ResolveModulesDirectory()
            : Path.GetFullPath(Path.IsPathRooted(configuredModules)
                ? configuredModules
                : Path.Combine(contentRoot, configuredModules));

        var logFile = _configuration["Serilog:FilePath"] ?? "logs/dotnetcloud-.log";
        var logDirectory = ResolveLogDirectory(contentRoot, logFile);

        var version = typeof(CoreAdminOperationsService).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(CoreAdminOperationsService).Assembly.GetName().Version?.ToString(3)
            ?? "unknown";
        var plusIndex = version.IndexOf('+');
        if (plusIndex > 0)
        {
            version = version[..plusIndex];
        }

        var dbContext = services.GetService<CoreDbContext>();
        var enabledModules = dbContext is null
            ? Array.Empty<string>()
            : dbContext.InstalledModules
                .AsNoTracking()
                .Where(module => module.Status == ModuleInstallStatus.Enabled)
                .OrderBy(module => module.ModuleId)
                .Select(module => module.ModuleId)
                .ToArray();

        return new AdminOperationsOptions
        {
            ModulesDirectory = modulesDirectory,
            LogDirectory = logDirectory,
            HttpPort = _configuration.GetValue("Kestrel:HttpPort", 5080),
            HttpsPort = _configuration.GetValue("Kestrel:HttpsPort", 5443),
            HttpsEnabled = _configuration.GetValue("Kestrel:EnableHttps", true),
            DatabaseProvider = _configuration["Database:Provider"] ?? string.Empty,
            EnabledModules = enabledModules,
            HostedInCoreProcess = true,
            Version = version
        };
    }

    private static string ResolveLogDirectory(string contentRoot, string logFilePath)
    {
        var full = Path.GetFullPath(Path.IsPathRooted(logFilePath)
            ? logFilePath
            : Path.Combine(contentRoot, logFilePath));
        return Path.GetDirectoryName(full) ?? Path.Combine(contentRoot, "logs");
    }

    private async Task AuditAsync(
        Guid? actingUserId,
        IReadOnlyList<string> roles,
        AdminOperationRequest request,
        AdminOperationResult result,
        CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var audit = scope.ServiceProvider.GetService<IAuditLogger>();
            if (audit is null)
            {
                return;
            }

            var operation = AdminOperationsCatalog.Allowed.Contains(request.Operation)
                ? request.Operation
                : "(unknown)";
            var moduleId = string.IsNullOrWhiteSpace(request.ModuleId)
                ? "-"
                : LogSanitizer.Sanitize(request.ModuleId);
            var level = string.IsNullOrWhiteSpace(request.Level)
                ? "-"
                : LogSanitizer.Sanitize(request.Level);
            var detail = result.ErrorMessage is null
                ? string.Empty
                : $"; detail={LogSanitizer.Sanitize(result.ErrorMessage)}";
            var duration = result.Duration is null
                ? "-"
                : result.Duration.Value.TotalMilliseconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture);

            var entry = new AuditEntry
            {
                // Record the caller's actual roles — a denied non-administrator must not be
                // audited as an Administrator.
                Caller = actingUserId is { } userId && userId != Guid.Empty
                    ? new CallerContext(userId, roles, CallerType.User)
                    : CallerContext.CreateSystemContext(),
                ModuleId = AuditModuleId,
                Action = result.Succeeded
                    ? AuditAction.AdminOperationExecuted
                    : AuditAction.AdminOperationDenied,
                EntityType = "AdminOperation",
                EntityId = request.ConversationId ?? Guid.NewGuid(),
                Description =
                    $"operation={operation}; module={moduleId}; lines={request.Lines?.ToString() ?? "-"}; " +
                    $"level={level}; conversation={request.ConversationId?.ToString() ?? "-"}; " +
                    $"outcome={result.Status}; durationMs={duration}{detail}"
            };

            await audit.LogAsync(entry, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "Could not record the administration operation audit row ({ExceptionType})",
                ex.GetType().Name);
        }
    }
}
