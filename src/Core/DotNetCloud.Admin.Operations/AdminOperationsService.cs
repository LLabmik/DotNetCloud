using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DotNetCloud.Core;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Modules;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.Store;
using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.ModulePackaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Admin.Operations;

/// <summary>
/// Shared execution engine for the allowlisted administration operations used by both the CLI
/// and the core <see cref="IAdminOperations"/> capability.
/// </summary>
public sealed class AdminOperationsService
{
    private const int MaxLogLineLength = 2000;
    private readonly CoreDbContext _dbContext;
    private readonly AdminOperationsOptions _options;
    private readonly IProcessSupervisor? _supervisor;
    private readonly IModulePackageInstaller? _installer;
    private readonly IModuleStoreService? _store;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AdminOperationsService>? _logger;

    /// <summary>Initializes a new <see cref="AdminOperationsService"/>.</summary>
    /// <param name="dbContext">Core database context.</param>
    /// <param name="options">Runtime paths and display values.</param>
    /// <param name="supervisor">Optional process supervisor for in-process lifecycle control.</param>
    /// <param name="installer">Optional module package installer for rollback.</param>
    /// <param name="store">Optional module store used to report withdrawn versions.</param>
    /// <param name="timeProvider">Optional clock.</param>
    /// <param name="logger">Optional logger.</param>
    public AdminOperationsService(
        CoreDbContext dbContext,
        AdminOperationsOptions options,
        IProcessSupervisor? supervisor = null,
        IModulePackageInstaller? installer = null,
        IModuleStoreService? store = null,
        TimeProvider? timeProvider = null,
        ILogger<AdminOperationsService>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(options);

        _dbContext = dbContext;
        _options = options;
        _supervisor = supervisor;
        _installer = installer;
        _store = store;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger;
    }

    /// <summary>Gets the options this service was created with.</summary>
    public AdminOperationsOptions Options => _options;

    /// <summary>Executes one validated administration operation.</summary>
    /// <param name="request">The operation request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The sanitized and capped outcome.</returns>
    public async Task<AdminOperationResult> ExecuteAsync(
        AdminOperationRequest request,
        CancellationToken cancellationToken = default)
    {
        var operation = request?.Operation ?? string.Empty;

        if (!AdminOperationsCatalog.TryValidate(request, out var validationError))
        {
            return AdminOperationResult.Denied(
                operation,
                AdminOperationStatus.Refused,
                validationError);
        }

        var stopwatch = Stopwatch.GetTimestamp();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(AdminOperationLimits.Timeout);

        try
        {
            var result = await DispatchAsync(request!, timeout.Token).ConfigureAwait(false);
            var duration = Stopwatch.GetElapsedTime(stopwatch);

            if (result.Succeeded)
            {
                return result with
                {
                    Output = AdminOperationOutputGuard.SanitizeAndLimit(result.Output, operation),
                    ErrorMessage = null,
                    Duration = duration
                };
            }

            return result with
            {
                Output = null,
                ErrorMessage = AdminOperationOutputGuard.SanitizeAndLimit(result.ErrorMessage, operation),
                Duration = duration
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return AdminOperationResult.Failure(
                operation,
                AdminOperationStatus.Failed,
                $"The operation did not complete within {AdminOperationLimits.Timeout.TotalSeconds:0} seconds.",
                Stopwatch.GetElapsedTime(stopwatch));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(
                "Administration operation {Operation} failed with {ExceptionType}",
                LogSanitizer.Sanitize(AdminOperationsOutputName(operation)),
                ex.GetType().Name);

            return AdminOperationResult.Failure(
                operation,
                AdminOperationStatus.Failed,
                "The administration operation failed.",
                Stopwatch.GetElapsedTime(stopwatch));
        }
    }

    private async Task<AdminOperationResult> DispatchAsync(
        AdminOperationRequest request,
        CancellationToken cancellationToken) =>
        request.Operation switch
        {
            AdminOperationNames.ModuleList => await ListModulesAsync(request, cancellationToken),
            AdminOperationNames.ModuleInfo => await GetModuleInfoAsync(request, cancellationToken),
            AdminOperationNames.ModuleVerify => await VerifyModuleAsync(request, cancellationToken),
            AdminOperationNames.ModuleStart => await ChangeModuleStatusAsync(
                request, ModuleInstallStatus.Enabled, "started", cancellationToken),
            AdminOperationNames.ModuleStop => await ChangeModuleStatusAsync(
                request, ModuleInstallStatus.Disabled, "stopped", cancellationToken),
            AdminOperationNames.ModuleRestart => await RestartModuleAsync(request, cancellationToken),
            AdminOperationNames.ModuleRollback => await RollbackModuleAsync(request, cancellationToken),
            AdminOperationNames.LogsTail => await TailLogsAsync(request, cancellationToken),
            AdminOperationNames.Version => GetVersion(request),
            AdminOperationNames.ServiceStatus => await GetServiceStatusAsync(request, cancellationToken),
            AdminOperationNames.Status => await GetOverallStatusAsync(request, cancellationToken),
            AdminOperationNames.ComponentStatus => await GetComponentStatusAsync(request, cancellationToken),
            AdminOperationNames.ComponentRestart => RestartComponent(request),
            _ => AdminOperationResult.Denied(
                request.Operation,
                AdminOperationStatus.Refused,
                "That administration operation is not allowed.")
        };

    private async Task<AdminOperationResult> ListModulesAsync(
        AdminOperationRequest request,
        CancellationToken cancellationToken)
    {
        var modules = await _dbContext.InstalledModules
            .AsNoTracking()
            .Include(m => m.CapabilityGrants)
            .OrderBy(m => m.ModuleId)
            .ToListAsync(cancellationToken);

        if (modules.Count == 0)
        {
            return AdminOperationResult.Success(request.Operation, "No modules installed.");
        }

        var output = new StringBuilder();
        output.AppendLine("Module ID | Version | Status | Trust | Sandbox | Capabilities | Installed");
        output.AppendLine("----------|---------|--------|-------|---------|--------------|----------");

        foreach (var module in modules)
        {
            var granted = module.CapabilityGrants?.Count(grant =>
                string.Equals(grant.Status, ModuleCapabilityGrantStatus.Granted, StringComparison.OrdinalIgnoreCase)) ?? 0;
            output.Append(module.ModuleId).Append(" | ")
                .Append(module.Version).Append(" | ")
                .Append(module.Status).Append(" | ")
                .Append(module.TrustTier).Append(" | ")
                .Append(module.SandboxStatus).Append(" | ")
                .Append(granted).Append(" | ")
                .AppendLine(module.InstalledAt.ToString("yyyy-MM-dd"));
        }

        output.Append("Total: ").Append(modules.Count).Append(" module(s)");

        if (_store is not null)
        {
            var warnings = await GetWithdrawalWarningsAsync(modules, cancellationToken);
            foreach (var warning in warnings)
            {
                output.AppendLine().Append("Warning: ").Append(warning);
            }
        }

        return AdminOperationResult.Success(request.Operation, output.ToString());
    }

    private async Task<IReadOnlyList<string>> GetWithdrawalWarningsAsync(
        IReadOnlyList<InstalledModule> modules,
        CancellationToken cancellationToken)
    {
        var storeInstalls = modules.Where(module => module.TrustTier == ModuleTrustTier.Store).ToList();
        if (storeInstalls.Count == 0 || _store is null)
        {
            return [];
        }

        IReadOnlyList<ModuleStorePackage> catalogue;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            catalogue = await _store.ListPackagesAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is ModulePackageException or IOException
                                       or UnauthorizedAccessException or HttpRequestException
                                       or OperationCanceledException)
        {
            return [];
        }

        var warnings = new List<string>();
        foreach (var module in storeInstalls)
        {
            var listed = catalogue
                .Where(package => string.Equals(package.ModuleId, module.ModuleId, StringComparison.Ordinal))
                .ToList();
            var available = listed
                .Where(package => !package.Yanked)
                .OrderByDescending(package => package.Version, ModuleStoreVersionComparer.Instance)
                .FirstOrDefault();
            var entry = listed.FirstOrDefault(package =>
                string.Equals(package.Version, module.Version, StringComparison.Ordinal));
            var upgrade = available is null ? string.Empty : $" Upgrade to {available.Version} is available.";

            if (entry is null)
            {
                warnings.Add($"{module.ModuleId} {module.Version}: no longer published by the store.{upgrade}");
            }
            else if (entry.Yanked)
            {
                warnings.Add(
                    $"{module.ModuleId} {module.Version}: withdrawn ({entry.YankSeverity ?? "deprecation"}) — " +
                    $"{entry.YankReason ?? "no reason recorded"}.{upgrade}");
            }
        }

        return warnings;
    }

    private async Task<AdminOperationResult> GetModuleInfoAsync(
        AdminOperationRequest request,
        CancellationToken cancellationToken)
    {
        var module = await _dbContext.InstalledModules
            .AsNoTracking()
            .Include(m => m.CapabilityGrants)
            .FirstOrDefaultAsync(m => m.ModuleId == request.ModuleId, cancellationToken);

        if (module is null)
        {
            return AdminOperationResult.Failure(
                request.Operation,
                AdminOperationStatus.NotFound,
                $"Module '{request.ModuleId}' is not installed.");
        }

        var moduleDirectory = ResolveModuleDirectory(request.ModuleId!);
        var manifest = TryReadManifest(Path.Combine(moduleDirectory, "manifest.json"));
        var receipt = TryReadReceipt(Path.Combine(moduleDirectory, "install-receipt.json"));

        var output = new StringBuilder();
        output.AppendLine($"Module {module.ModuleId}");
        output.Append("Version: ").AppendLine(module.Version);
        output.Append("Status: ").AppendLine(module.Status);
        output.Append("Trust tier: ").AppendLine(module.TrustTier.ToString());
        output.Append("Data store: ").AppendLine(module.DataStoreMode.ToString());
        output.Append("Sandbox: ").AppendLine(module.SandboxStatus.ToString());
        output.Append("Publisher: ").AppendLine(module.PublisherId ?? "(none)");
        output.Append("Signed by: ").AppendLine(module.SignedByKeyId ?? "(unverified / bundled)");
        output.Append("Installed: ").AppendLine(module.InstalledAt.ToString("yyyy-MM-dd HH:mm 'UTC'"));
        output.Append("Directory: ").AppendLine(moduleDirectory);
        output.Append("Capability grants: ").AppendLine(
            module.CapabilityGrants.Count == 0
                ? "(none)"
                : string.Join(", ", module.CapabilityGrants.Select(grant => grant.CapabilityName)));

        if (manifest is not null)
        {
            output.Append("Manifest: v").AppendLine(manifest.ManifestVersion.ToString());
            output.Append("Manifest capabilities: ").AppendLine(
                manifest.Capabilities.Count == 0 ? "(none)" : string.Join(", ", manifest.Capabilities));
        }

        if (receipt is not null)
        {
            output.Append("Package: ").AppendLine(receipt.PackageFile ?? "(unknown)");
            output.Append("Package hash: ").AppendLine(receipt.Sha256 ?? "(none)");
            output.Append("Install receipt: ").AppendLine(receipt.Unverified ? "UNVERIFIED" : "verified");
        }

        return AdminOperationResult.Success(request.Operation, output.ToString().TrimEnd());
    }

    private async Task<AdminOperationResult> VerifyModuleAsync(
        AdminOperationRequest request,
        CancellationToken cancellationToken)
    {
        var module = await _dbContext.InstalledModules
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.ModuleId == request.ModuleId, cancellationToken);

        if (module is null)
        {
            return AdminOperationResult.Failure(
                request.Operation,
                AdminOperationStatus.NotFound,
                $"Module '{request.ModuleId}' is not installed.");
        }

        var moduleDirectory = ResolveModuleDirectory(request.ModuleId!);
        if (!Directory.Exists(moduleDirectory))
        {
            return AdminOperationResult.Failure(
                request.Operation,
                AdminOperationStatus.Failed,
                $"Module '{request.ModuleId}' has no installed directory.");
        }

        var manifestPath = Path.Combine(moduleDirectory, "manifest.json");
        var manifest = TryReadManifest(manifestPath);
        if (manifest is not null)
        {
            if (!string.IsNullOrWhiteSpace(manifest.Id)
                && !string.Equals(manifest.Id, module.ModuleId, StringComparison.Ordinal))
            {
                return AdminOperationResult.Failure(
                    request.Operation,
                    AdminOperationStatus.Failed,
                    "The module manifest id does not match the installed record.");
            }

            if (!string.IsNullOrWhiteSpace(manifest.Version)
                && !string.Equals(manifest.Version, module.Version, StringComparison.Ordinal))
            {
                return AdminOperationResult.Failure(
                    request.Operation,
                    AdminOperationStatus.Failed,
                    "The module manifest version does not match the installed record.");
            }
        }

        var receiptPath = Path.Combine(moduleDirectory, "install-receipt.json");
        var receipt = TryReadReceipt(receiptPath);
        if (receipt is null)
        {
            return AdminOperationResult.Success(
                request.Operation,
                $"Module {module.ModuleId} {module.Version}: directory present; no install receipt (bundled or local module).");
        }

        if (!string.IsNullOrWhiteSpace(receipt.ModuleId)
            && !string.Equals(receipt.ModuleId, module.ModuleId, StringComparison.Ordinal))
        {
            return AdminOperationResult.Failure(
                request.Operation,
                AdminOperationStatus.Failed,
                "The install receipt module id does not match the installed record.");
        }

        if (!string.IsNullOrWhiteSpace(receipt.Version)
            && !string.Equals(receipt.Version, module.Version, StringComparison.Ordinal))
        {
            return AdminOperationResult.Failure(
                request.Operation,
                AdminOperationStatus.Failed,
                "The install receipt version does not match the installed record.");
        }

        var entryPointVerified = "not recorded";
        if (!string.IsNullOrWhiteSpace(receipt.EntryPoint)
            && !string.IsNullOrWhiteSpace(receipt.EntryPointSha256))
        {
            var entryPointPath = ResolveContainedPath(moduleDirectory, receipt.EntryPoint);
            if (!File.Exists(entryPointPath))
            {
                return AdminOperationResult.Failure(
                    request.Operation,
                    AdminOperationStatus.Failed,
                    "The installed module entry point is missing.");
            }

            await using var stream = File.OpenRead(entryPointPath);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
            if (!string.Equals(hash, receipt.EntryPointSha256, StringComparison.OrdinalIgnoreCase))
            {
                return AdminOperationResult.Failure(
                    request.Operation,
                    AdminOperationStatus.Failed,
                    "The installed module assembly does not match its install receipt.");
            }

            entryPointVerified = "verified";
        }

        var signature = string.IsNullOrWhiteSpace(receipt.KeyId)
            ? "unsigned"
            : $"key {receipt.KeyId}";
        var warning = receipt.Unverified ? " UNVERIFIED INSTALL." : string.Empty;

        return AdminOperationResult.Success(
            request.Operation,
            $"Module {module.ModuleId} {module.Version}: receipt matches installed record; " +
            $"signature {signature}; entry point {entryPointVerified}.{warning}");
    }

    private async Task<AdminOperationResult> ChangeModuleStatusAsync(
        AdminOperationRequest request,
        string newStatus,
        string verb,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ModuleId);

        var module = await _dbContext.InstalledModules
            .AsTracking()
            .FirstOrDefaultAsync(m => m.ModuleId == request.ModuleId, cancellationToken);

        if (module is null)
        {
            return AdminOperationResult.Failure(
                request.Operation,
                AdminOperationStatus.NotFound,
                $"Module '{request.ModuleId}' is not installed.");
        }

        if (newStatus == ModuleInstallStatus.Disabled
            && (module.IsRequired || RequiredModules.IsRequired(module.ModuleId)))
        {
            return AdminOperationResult.Denied(
                request.Operation,
                AdminOperationStatus.Refused,
                $"Module '{request.ModuleId}' is architecturally required and cannot be stopped or disabled.");
        }

        if (_supervisor is not null)
        {
            if (newStatus == ModuleInstallStatus.Enabled)
            {
                await _supervisor.StartModuleAsync(module.ModuleId, cancellationToken);
            }
            else
            {
                await _supervisor.StopModuleAsync(module.ModuleId, cancellationToken);
            }
        }

        module.Status = newStatus;
        module.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
        await _dbContext.SaveChangesAsync(cancellationToken);

        return AdminOperationResult.Success(
            request.Operation,
            $"Module '{request.ModuleId}' {verb}.");
    }

    private async Task<AdminOperationResult> RestartModuleAsync(
        AdminOperationRequest request,
        CancellationToken cancellationToken)
    {
        var module = await _dbContext.InstalledModules
            .AsTracking()
            .FirstOrDefaultAsync(m => m.ModuleId == request.ModuleId, cancellationToken);

        if (module is null)
        {
            return AdminOperationResult.Failure(
                request.Operation,
                AdminOperationStatus.NotFound,
                $"Module '{request.ModuleId}' is not installed.");
        }

        if (_supervisor is not null)
        {
            await _supervisor.RestartModuleAsync(module.ModuleId, cancellationToken);
            module.Status = ModuleInstallStatus.Enabled;
            module.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        else
        {
            module.Status = ModuleInstallStatus.RestartPending;
            module.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        return AdminOperationResult.Success(
            request.Operation,
            $"Restart of module '{request.ModuleId}' requested.");
    }

    private async Task<AdminOperationResult> RollbackModuleAsync(
        AdminOperationRequest request,
        CancellationToken cancellationToken)
    {
        if (_installer is null)
        {
            return AdminOperationResult.Failure(
                request.Operation,
                AdminOperationStatus.Failed,
                "Module rollback is not available in this host.");
        }

        var result = await _installer.RollbackAsync(request.ModuleId!, cancellationToken);
        if (!result.Success)
        {
            return AdminOperationResult.Failure(
                request.Operation,
                AdminOperationStatus.Failed,
                result.Error ?? "The rollback failed.");
        }

        return AdminOperationResult.Success(
            request.Operation,
            $"Rolled {request.ModuleId} back to {result.Version} (was {result.PreviousVersion}).");
    }

    private async Task<AdminOperationResult> TailLogsAsync(
        AdminOperationRequest request,
        CancellationToken cancellationToken)
    {
        var logDirectory = _options.LogDirectory;
        if (string.IsNullOrWhiteSpace(logDirectory) || !Directory.Exists(logDirectory))
        {
            return AdminOperationResult.Success(request.Operation, "No log directory was found.");
        }

        var logRoot = Path.GetFullPath(logDirectory);
        var logFiles = Directory.GetFiles(logRoot, "*.log")
            .Concat(Directory.GetFiles(logRoot, "*.txt"))
            .Where(path => string.Equals(Path.GetExtension(path), ".log", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(Path.GetExtension(path), ".txt", StringComparison.OrdinalIgnoreCase))
            .Select(path => new FileInfo(path))
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .ToArray();

        if (logFiles.Length == 0)
        {
            return AdminOperationResult.Success(request.Operation, "No log files were found.");
        }

        var selected = logFiles[0];
        var fullPath = ResolveContainedPath(logRoot, selected.Name);
        var lineCount = Math.Min(
            request.Lines ?? 50,
            AdminOperationLimits.MaxLogLines);

        // Stream the file once and keep only the last N matching lines in a bounded ring, so a
        // large log cannot be buffered in memory just to be truncated afterwards.
        var tail = new Queue<string>(lineCount);
        await foreach (var line in File.ReadLinesAsync(fullPath, cancellationToken))
        {
            if (!MatchesLevel(line, request.Level))
            {
                continue;
            }

            var bounded = line.Length > MaxLogLineLength
                ? line[..MaxLogLineLength] + "…"
                : line;
            if (tail.Count == lineCount)
            {
                tail.Dequeue();
            }

            tail.Enqueue(bounded);
        }

        var content = string.Join('\n', tail);

        return AdminOperationResult.Success(
            request.Operation,
            content.Length == 0
                ? $"No matching lines in {selected.Name}."
                : $"Reading: {selected.Name}\n{content}");
    }

    private AdminOperationResult GetVersion(AdminOperationRequest request)
    {
        var version = string.IsNullOrWhiteSpace(_options.Version) ? "unknown" : _options.Version;

        var output = new StringBuilder();
        output.Append("DotNetCloud version: ").AppendLine(version);
        output.Append("Runtime: ").AppendLine(AdminOperationsOptions.RuntimeDescription);
        output.Append("OS: ").AppendLine(AdminOperationsOptions.OsDescription);
        output.Append("Architecture: ").AppendLine(AdminOperationsOptions.Architecture);
        if (!string.IsNullOrWhiteSpace(_options.DatabaseProvider))
        {
            output.Append("Database: ").AppendLine(_options.DatabaseProvider);
        }

        return AdminOperationResult.Success(request.Operation, output.ToString().TrimEnd());
    }

    private async Task<AdminOperationResult> GetServiceStatusAsync(
        AdminOperationRequest request,
        CancellationToken cancellationToken)
    {
        var output = new StringBuilder();
        output.Append("Server: ");

        var httpListening = await IsPortListeningAsync(_options.HttpPort, cancellationToken);
        var httpsListening = _options.HttpsEnabled
            && await IsPortListeningAsync(_options.HttpsPort, cancellationToken);
        var health = await CheckHealthAsync(_options.HttpPort, cancellationToken);

        if (_options.HostedInCoreProcess)
        {
            using var current = Process.GetCurrentProcess();
            output.AppendLine("Running");
            output.Append("PID: ").AppendLine(current.Id.ToString());
            output.Append("Memory: ").Append(current.WorkingSet64 / 1024 / 1024).AppendLine(" MB");
            output.Append("Uptime: ")
                .AppendLine((DateTime.Now - current.StartTime).ToString(@"d\.hh\:mm\:ss"));
        }
        else
        {
            var pidFile = _options.ResolvePidFilePath();
            if (!File.Exists(pidFile) || !int.TryParse(File.ReadAllText(pidFile).Trim(), out var pid))
            {
                output.AppendLine("Stopped");
            }
            else
            {
                try
                {
                    using var process = Process.GetProcessById(pid);
                    if (process.HasExited)
                    {
                        output.AppendLine("Stopped");
                    }
                    else
                    {
                        output.AppendLine("Running");
                        output.Append("PID: ").AppendLine(pid.ToString());
                        output.Append("Memory: ").Append(process.WorkingSet64 / 1024 / 1024).AppendLine(" MB");
                        output.Append("Uptime: ").AppendLine(
                            (DateTime.Now - process.StartTime).ToString(@"d\.hh\:mm\:ss"));
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException
                                               or System.ComponentModel.Win32Exception)
                {
                    output.AppendLine("Stopped");
                }
            }
        }

        output.Append("HTTP port: ").Append(_options.HttpPort)
            .Append(" (").Append(httpListening ? "listening" : "not listening").AppendLine(")");
        output.Append("HTTP health: ").AppendLine(
            health == HealthProbeResult.Healthy
                ? "Healthy"
                : health == HealthProbeResult.Unhealthy ? "Unhealthy" : "Unreachable");

        if (_options.HttpsEnabled)
        {
            output.Append("HTTPS port: ").Append(_options.HttpsPort)
                .Append(" (").Append(httpsListening ? "listening" : "not listening").AppendLine(")");
        }

        if (!string.IsNullOrWhiteSpace(_options.DatabaseProvider))
        {
            output.Append("Database: ").AppendLine(_options.DatabaseProvider);
        }

        if (_options.EnabledModules.Count > 0)
        {
            output.Append("Modules: ").AppendLine(string.Join(", ", _options.EnabledModules));
        }

        return AdminOperationResult.Success(request.Operation, output.ToString().TrimEnd());
    }

    private async Task<AdminOperationResult> GetOverallStatusAsync(
        AdminOperationRequest request,
        CancellationToken cancellationToken)
    {
        var service = await GetServiceStatusAsync(request, cancellationToken);
        var modules = await ListModulesAsync(request, cancellationToken);

        var output = new StringBuilder();
        output.AppendLine("[service]");
        output.AppendLine(service.Output ?? "(no service status)");
        output.AppendLine();
        output.AppendLine("[modules]");
        output.AppendLine(modules.Output ?? "(no module list)");

        return AdminOperationResult.Success(request.Operation, output.ToString().TrimEnd());
    }

    private async Task<AdminOperationResult> GetComponentStatusAsync(
        AdminOperationRequest request,
        CancellationToken cancellationToken)
    {
        var component = AdminOperationCatalog.NormalizeComponent(request.Component);
        if (!AdminOperationCatalog.IsComponentAllowed(component))
        {
            return AdminOperationResult.Denied(
                request.Operation,
                AdminOperationStatus.Refused,
                $"Unknown component '{component}'. Known components: {string.Join(", ", AdminOperationCatalog.AllowedComponents)}.");
        }

        var output = new StringBuilder();
        switch (component)
        {
            case "database":
            {
                var canConnect = false;
                try
                {
                    canConnect = await _dbContext.Database.CanConnectAsync(cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception)
                {
                    canConnect = false;
                }

                output.Append("Database: ").AppendLine(canConnect ? "Healthy" : "Unhealthy");
                if (!string.IsNullOrWhiteSpace(_options.DatabaseProvider))
                {
                    output.Append("Provider: ").AppendLine(_options.DatabaseProvider);
                }

                if (canConnect)
                {
                    try
                    {
                        var pending = (await _dbContext.Database.GetPendingMigrationsAsync(cancellationToken))
                            .ToList();
                        output.Append("Pending migrations: ").AppendLine(pending.Count.ToString());
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        output.AppendLine("Pending migrations: unknown");
                    }
                }

                break;
            }

            case "modules":
            {
                var modules = await _dbContext.InstalledModules
                    .AsNoTracking()
                    .OrderBy(module => module.ModuleId)
                    .ToListAsync(cancellationToken);

                output.Append("Installed: ").AppendLine(modules.Count.ToString());
                output.Append("Enabled: ").AppendLine(
                    modules.Count(module => module.Status == ModuleInstallStatus.Enabled).ToString());
                output.Append("Disabled: ").AppendLine(
                    modules.Count(module => module.Status == ModuleInstallStatus.Disabled).ToString());
                output.Append("Failed: ").AppendLine(
                    modules.Count(module => module.Status == ModuleInstallStatus.Failed).ToString());
                break;
            }

            case "server":
            {
                var service = await GetServiceStatusAsync(request, cancellationToken);
                output.AppendLine(service.Output ?? "Server: unknown");
                break;
            }

            default:
            {
                // signalr / grpc live inside the server process.
                output.Append(component)
                    .AppendLine(" is part of the server process; use service.status for listener state.");
                break;
            }
        }

        return AdminOperationResult.Success(request.Operation, output.ToString().TrimEnd());
    }

    private AdminOperationResult RestartComponent(AdminOperationRequest request)
    {
        var component = AdminOperationCatalog.NormalizeComponent(request.Component);
        if (!AdminOperationCatalog.IsComponentAllowed(component))
        {
            return AdminOperationResult.Denied(
                request.Operation,
                AdminOperationStatus.Refused,
                $"Unknown component '{component}'. Known components: {string.Join(", ", AdminOperationCatalog.AllowedComponents)}.");
        }

        return AdminOperationResult.Success(
            request.Operation,
            $"Component '{component}' is part of the server process. Restart the server " +
            "(admin UI or the dotnetcloud restart command) to restart it.");
    }

    /// <summary>
    /// Writes a module's persisted lifecycle status with tracking, matching the CLI's reconcile
    /// semantics.
    /// </summary>
    /// <param name="db">The context to write through.</param>
    /// <param name="moduleId">The module whose status changes.</param>
    /// <param name="status">The status to persist.</param>
    /// <returns><see langword="true"/> when a row was found and written.</returns>
    public static async Task<bool> TrySetLifecycleStatusAsync(
        CoreDbContext db,
        string moduleId,
        string status)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        var module = await db.InstalledModules
            .AsTracking()
            .FirstOrDefaultAsync(m => m.ModuleId == moduleId);

        if (module is null)
        {
            return false;
        }

        module.Status = status;
        module.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        return true;
    }

    private string ResolveModuleDirectory(string moduleId)
    {
        if (!AdminOperationsCatalog.IsValidModuleId(moduleId))
        {
            throw new InvalidOperationException("Invalid module id.");
        }

        var modulesRoot = Path.GetFullPath(_options.ModulesDirectory);
        return ResolveContainedPath(modulesRoot, moduleId);
    }

    private static string ResolveContainedPath(string rootDirectory, string relativeName)
    {
        var root = Path.GetFullPath(rootDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rootWithSeparator = root + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, relativeName));

        if (full.Length <= rootWithSeparator.Length
            || full.IndexOf(rootWithSeparator, StringComparison.Ordinal) != 0)
        {
            throw new InvalidOperationException("The requested path escapes its directory.");
        }

        var relative = Path.GetRelativePath(root, full);
        var firstSegment = relative.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();

        if (Path.IsPathRooted(relative)
            || string.Equals(relative, ".", StringComparison.Ordinal)
            || string.Equals(firstSegment, "..", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The requested path escapes its directory.");
        }

        return full;
    }

    private static ModuleManifestSnapshot? TryReadManifest(string manifestPath)
    {
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(manifestPath);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });

            var root = document.RootElement;
            var manifestVersion = root.TryGetProperty("manifestVersion", out var versionElement)
                                   && versionElement.TryGetInt32(out var parsedVersion)
                ? parsedVersion
                : 1;

            var id = GetString(root, "id");
            var version = GetString(root, "version");
            var capabilities = new List<string>();
            foreach (var property in new[] { "capabilities", "requiredCapabilities" })
            {
                if (!root.TryGetProperty(property, out var array) || array.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                capabilities.AddRange(array.EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString() ?? string.Empty)
                    .Where(value => value.Length > 0));
                if (capabilities.Count > 0)
                {
                    break;
                }
            }

            return new ModuleManifestSnapshot(manifestVersion, id, version, capabilities);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static InstallReceiptSnapshot? TryReadReceipt(string receiptPath)
    {
        if (!File.Exists(receiptPath))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(receiptPath);
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;

            return new InstallReceiptSnapshot(
                GetString(root, "moduleId"),
                GetString(root, "version"),
                GetString(root, "packageFile"),
                GetString(root, "sha256"),
                GetString(root, "keyId"),
                GetString(root, "entryPoint"),
                GetString(root, "entryPointSha256"),
                GetBool(root, "unverified"));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? GetString(JsonElement root, string propertyName)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.String)
            {
                return property.Value.GetString();
            }
        }

        return null;
    }

    private static bool GetBool(JsonElement root, string propertyName)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                return property.Value.GetBoolean();
            }
        }

        return false;
    }

    // Serilog writes its level inside the timestamp bracket, e.g.
    // "[2026-12-26 10:00:00.000 +00:00 INF] ..." (see SerilogConfiguration.OutputTemplate).
    private static bool MatchesLevel(string line, string? level)
    {
        if (string.IsNullOrWhiteSpace(level))
        {
            return true;
        }

        var token = level.Trim().ToUpperInvariant() switch
        {
            "DEBUG" or "DBG" => "DBG",
            "INFORMATION" or "INFO" or "INF" => "INF",
            "WARNING" or "WARN" or "WRN" => "WRN",
            "ERROR" or "ERR" => "ERR",
            "FATAL" or "FTL" => "FTL",
            _ => null
        };

        if (token is null)
        {
            return true;
        }

        return line.Contains($" {token}]", StringComparison.Ordinal)
            || line.Contains($"[{token}]", StringComparison.Ordinal);
    }

    private static async Task<bool> IsPortListeningAsync(int port, CancellationToken cancellationToken)
    {
        try
        {
            using var tcp = new TcpClient();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            await tcp.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
            return tcp.Connected;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            return false;
        }
    }

    private static async Task<HealthProbeResult> CheckHealthAsync(int port, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            using var response = await client.GetAsync($"http://127.0.0.1:{port}/health/live", timeout.Token);
            if (response.IsSuccessStatusCode)
            {
                return HealthProbeResult.Healthy;
            }

            return response.StatusCode == HttpStatusCode.ServiceUnavailable
                ? HealthProbeResult.Unhealthy
                : HealthProbeResult.Unreachable;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            return HealthProbeResult.Unreachable;
        }
    }

    private static string AdminOperationsOutputName(string operation) =>
        AdminOperationsCatalog.Allowed.Contains(operation) ? operation : "(unknown)";

    private enum HealthProbeResult
    {
        Healthy,
        Unhealthy,
        Unreachable
    }

    private sealed record ModuleManifestSnapshot(
        int ManifestVersion,
        string? Id,
        string? Version,
        IReadOnlyList<string> Capabilities);

    private sealed record InstallReceiptSnapshot(
        string? ModuleId,
        string? Version,
        string? PackageFile,
        string? Sha256,
        string? KeyId,
        string? EntryPoint,
        string? EntryPointSha256,
        bool Unverified);

}
