using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DotNetCloud.Core;
using DotNetCloud.Core.Admin;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Modules;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.Store;

namespace DotNetCloud.Admin.Operations;

/// <summary>
/// Default <see cref="IAdminOperationsService"/>. Runs one allowlisted operation against the core's
/// database, module directory and log directory, and returns capped, credential-scrubbed text.
/// </summary>
public sealed class AdminOperationsService : IAdminOperationsService
{
    private const string LogDirectoryEnvironmentVariable = "DOTNETCLOUD_LOG_DIR";
    private const string ModulesDirectoryEnvironmentVariable = "DOTNETCLOUD_MODULES_DIR";

    /// <summary>Milliseconds-since-boot value captured when this type was first used (uptime fallback).</summary>
    private static readonly long FallbackStartedAtMilliseconds = Environment.TickCount64;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<AdminOperationsService> _logger;
    private readonly AdminOperationsOptions _options;

    /// <summary>Initializes a new instance of the <see cref="AdminOperationsService"/> class.</summary>
    /// <param name="scopeFactory">Factory used to create a scope for the core database and services.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="options">Optional configuration.</param>
    public AdminOperationsService(
        IServiceScopeFactory scopeFactory,
        ILogger<AdminOperationsService> logger,
        AdminOperationsOptions? options = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _options = options ?? new AdminOperationsOptions();
    }

    /// <inheritdoc />
    public async Task<AdminOperationResult> ExecuteAsync(
        AdminOperationInvocation invocation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invocation);

        var validationError = AdminOperationCatalog.Validate(invocation, out var definition);
        if (validationError is not null)
        {
            return validationError;
        }

        var moduleId = invocation.ModuleId?.Trim() ?? string.Empty;

        try
        {
            var result = definition.Name switch
            {
                AdminOperationCatalog.ModuleList => await ListModulesAsync(cancellationToken),
                AdminOperationCatalog.ModuleInfo => await ShowModuleInfoAsync(moduleId, cancellationToken),
                AdminOperationCatalog.ModuleVerify => VerifyModuleAsync(moduleId),
                AdminOperationCatalog.ModuleStart => await SetLifecycleStatusAsync(
                    moduleId, ModuleInstallStatus.Enabled, cancellationToken),
                AdminOperationCatalog.ModuleStop => await StopModuleAsync(moduleId, cancellationToken),
                AdminOperationCatalog.ModuleRestart => await SetLifecycleStatusAsync(
                    moduleId, ModuleInstallStatus.RestartPending, cancellationToken),
                AdminOperationCatalog.ModuleRollback => await RollbackModuleAsync(moduleId, cancellationToken),
                AdminOperationCatalog.LogsTail => TailLogs(invocation.Lines),
                AdminOperationCatalog.Version => AdminOperationResult.Ok(ResolveVersion()),
                AdminOperationCatalog.ServiceStatus => await ServiceStatusAsync(cancellationToken),
                _ => AdminOperationResult.Error(
                    AdminOperationResult.UnknownOperation,
                    $"Operation '{definition.Name}' is not implemented."),
            };

            return result with
            {
                Output = AdminOperationOutput.CapAndScrub(result.Output, _options.MaxOutputChars),
                ErrorMessage = AdminOperationOutput.Scrub(result.ErrorMessage),
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Admin operation {Operation} failed for module {ModuleId}",
                LogSanitizer.Sanitize(definition.Name),
                LogSanitizer.Sanitize(moduleId));

            return AdminOperationResult.Error(
                AdminOperationResult.Failed,
                $"The operation failed: {AdminOperationOutput.Scrub(ex.Message)}");
        }
    }

    private async Task<AdminOperationResult> ListModulesAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

        var modules = await db.InstalledModules
            .AsNoTracking()
            .OrderBy(module => module.ModuleId)
            .Select(module => new
            {
                module.ModuleId,
                module.Version,
                module.Status,
                module.IsRequired,
                module.TrustTier,
                module.SandboxStatus,
            })
            .ToListAsync(cancellationToken);

        if (modules.Count == 0)
        {
            return AdminOperationResult.Ok("No modules are installed.");
        }

        var lines = modules.Select(module => string.Create(
            CultureInfo.InvariantCulture,
            $"{module.ModuleId} {module.Version} status={module.Status} required={module.IsRequired} "
            + $"trust={module.TrustTier} sandbox={module.SandboxStatus}"));

        return AdminOperationResult.Ok(string.Join('\n', lines));
    }

    private async Task<AdminOperationResult> ShowModuleInfoAsync(
        string moduleId,
        CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

        var module = await db.InstalledModules
            .AsNoTracking()
            .Include(m => m.CapabilityGrants)
            .FirstOrDefaultAsync(m => m.ModuleId == moduleId, cancellationToken);

        if (module is null)
        {
            return ModuleNotFound(moduleId);
        }

        var grants = module.CapabilityGrants
            .Select(grant => grant.CapabilityName)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        var lines = new[]
        {
            $"module: {module.ModuleId}",
            $"version: {module.Version}",
            $"status: {module.Status}",
            $"required: {module.IsRequired}",
            $"trust tier: {module.TrustTier}",
            $"data store: {module.DataStoreMode}",
            $"sandbox: {module.SandboxStatus}",
            $"publisher: {module.PublisherId ?? "(none)"}",
            $"signed by: {module.SignedByKeyId ?? "(unverified / bundled)"}",
            $"installed: {module.InstalledAt.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture)}",
            $"updated: {module.UpdatedAt.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture)}",
            $"grants: {(grants.Length == 0 ? "(none)" : string.Join(", ", grants))}",
        };

        return AdminOperationResult.Ok(string.Join('\n', lines));
    }

    private AdminOperationResult VerifyModuleAsync(string moduleId)
    {
        InstalledModule? module;
        using (var scope = _scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
            module = db.InstalledModules.AsNoTracking().FirstOrDefault(m => m.ModuleId == moduleId);
        }

        if (module is null)
        {
            return ModuleNotFound(moduleId);
        }

        var modulesRoot = Path.GetFullPath(
            _options.ModulesDirectory
            ?? Environment.GetEnvironmentVariable(ModulesDirectoryEnvironmentVariable)
            ?? Path.Combine(AppContext.BaseDirectory, "modules"));
        var manifestPath = Path.GetFullPath(Path.Combine(modulesRoot, moduleId, "manifest.json"));

        // Non-weak containment guard: the relative path must stay inside the modules root.
        var relative = Path.GetRelativePath(modulesRoot, manifestPath);
        var firstSegment = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar])[0];
        if (string.Equals(relative, ".", StringComparison.Ordinal)
            || Path.IsPathRooted(relative)
            || string.Equals(firstSegment, "..", StringComparison.Ordinal))
        {
            return AdminOperationResult.Error(
                AdminOperationResult.Refused,
                "The module manifest path escapes the modules directory.");
        }

        if (!File.Exists(manifestPath))
        {
            return AdminOperationResult.Error(
                AdminOperationResult.Failed,
                $"Manifest not found for module '{moduleId}'.");
        }

        string? manifestId = null;
        string? manifestVersion = null;
        var capabilityCount = 0;

        try
        {
            using var stream = File.OpenRead(manifestPath);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return AdminOperationResult.Error(
                    AdminOperationResult.Failed,
                    $"Manifest for module '{moduleId}' is not a JSON object.");
            }

            var root = document.RootElement;
            manifestId = ReadString(root, "id");
            manifestVersion = ReadString(root, "version");

            foreach (var property in new[] { "capabilities", "requiredCapabilities" })
            {
                if (root.TryGetProperty(property, out var array) && array.ValueKind == JsonValueKind.Array)
                {
                    capabilityCount += array.EnumerateArray().Count(item => item.ValueKind == JsonValueKind.String);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return AdminOperationResult.Error(
                AdminOperationResult.Failed,
                $"Manifest for module '{moduleId}' could not be read: {ex.Message}");
        }

        var findings = new List<string>();
        if (manifestId is not null && !string.Equals(manifestId, module.ModuleId, StringComparison.Ordinal))
        {
            findings.Add($"manifest id '{manifestId}' does not match record '{module.ModuleId}'");
        }

        if (manifestVersion is not null && !string.Equals(manifestVersion, module.Version, StringComparison.Ordinal))
        {
            findings.Add($"manifest version '{manifestVersion}' does not match record '{module.Version}'");
        }

        var outputLines = new[]
        {
            $"module: {module.ModuleId}",
            $"manifest: present",
            $"manifest id: {manifestId ?? "(missing)"}",
            $"manifest version: {manifestVersion ?? "(missing)"}",
            $"record version: {module.Version}",
            $"status: {module.Status}",
            $"declared capabilities: {capabilityCount}",
            $"result: {(findings.Count == 0 ? "verified" : string.Join("; ", findings))}",
        };

        var output = string.Join('\n', outputLines);
        return findings.Count == 0
            ? AdminOperationResult.Ok(output)
            : AdminOperationResult.Error(
                AdminOperationResult.Failed,
                $"Manifest verification failed for module '{moduleId}': {string.Join("; ", findings)}");
    }

    private static string? ReadString(JsonElement root, string property)
        => root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private async Task<AdminOperationResult> SetLifecycleStatusAsync(
        string moduleId,
        string status,
        CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

        // CoreDbContext sets QueryTrackingBehavior.NoTracking globally: the row must be loaded with
        // AsTracking() or the mutation is silently discarded.
        var module = await db.InstalledModules
            .AsTracking()
            .FirstOrDefaultAsync(m => m.ModuleId == moduleId, cancellationToken);

        if (module is null)
        {
            return ModuleNotFound(moduleId);
        }

        module.Status = status;
        module.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);

        return AdminOperationResult.Ok(
            "module: " + module.ModuleId + "\n"
            + "requested status: " + status + "\n"
            + "A running server applies this on the next reconcile pass; no restart is required.");
    }

    private async Task<AdminOperationResult> StopModuleAsync(
        string moduleId,
        CancellationToken cancellationToken)
    {
        if (RequiredModules.IsRequired(moduleId))
        {
            return AdminOperationResult.Error(
                AdminOperationResult.Refused,
                $"Module '{moduleId}' is architecturally required and cannot be stopped.");
        }

        return await SetLifecycleStatusAsync(moduleId, ModuleInstallStatus.Disabled, cancellationToken);
    }

    private async Task<AdminOperationResult> RollbackModuleAsync(
        string moduleId,
        CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var installer = scope.ServiceProvider.GetService<IModulePackageInstaller>();

        if (installer is null)
        {
            return AdminOperationResult.Error(
                AdminOperationResult.Failed,
                "The module package installer is not available in this host.");
        }

        var result = await installer.RollbackAsync(moduleId, cancellationToken);
        if (!result.Success)
        {
            return AdminOperationResult.Error(
                AdminOperationResult.Failed,
                result.Error ?? $"The rollback of module '{moduleId}' failed.");
        }

        return AdminOperationResult.Ok(
            $"Rolled module '{moduleId}' back to {result.Version} (was {result.PreviousVersion}).");
    }

    private AdminOperationResult TailLogs(int? lines)
    {
        var logDirectory = _options.LogDirectory
            ?? Environment.GetEnvironmentVariable(LogDirectoryEnvironmentVariable)
            ?? Path.Combine(AppContext.BaseDirectory, "logs");

        if (!Directory.Exists(logDirectory))
        {
            return AdminOperationResult.Error(
                AdminOperationResult.Failed,
                "The core log directory does not exist.");
        }

        var newest = new DirectoryInfo(logDirectory)
            .GetFiles("dotnetcloud*.log")
            .Where(file => !file.Name.Contains("audit", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .FirstOrDefault();

        if (newest is null)
        {
            return AdminOperationResult.Error(
                AdminOperationResult.Failed,
                "No core log file was found.");
        }

        var count = AdminOperationCatalog.ClampLines(lines, _options.DefaultLogLines);
        var tail = ReadTail(newest, count);

        var header = $"file: {newest.Name}\nlines: {tail.Count}";
        return AdminOperationResult.Ok(tail.Count == 0 ? header : header + "\n" + string.Join('\n', tail));
    }

    private static List<string> ReadTail(FileInfo file, int lineCount)
    {
        var queue = new Queue<string>(lineCount);
        using var stream = new FileStream(
            file.FullName,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);

        while (reader.ReadLine() is { } line)
        {
            if (queue.Count == lineCount)
            {
                queue.Dequeue();
            }

            queue.Enqueue(line);
        }

        return [.. queue];
    }

    private string ResolveVersion()
        => _options.Version
            ?? typeof(AdminOperationsService).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(AdminOperationsService).Assembly.GetName().Version?.ToString()
            ?? "unknown";

    private async Task<AdminOperationResult> ServiceStatusAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

        var statuses = await db.InstalledModules
            .AsNoTracking()
            .Select(module => module.Status)
            .ToListAsync(cancellationToken);

        var enabled = statuses.Count(status => string.Equals(status, ModuleInstallStatus.Enabled, StringComparison.Ordinal));
        var disabled = statuses.Count(status => string.Equals(status, ModuleInstallStatus.Disabled, StringComparison.Ordinal));
        var uptime = GetProcessUptime();

        var lines = new[]
        {
            "core: running",
            $"version: {ResolveVersion()}",
            $"uptime: {uptime.ToString(@"d\.hh\:mm\:ss", CultureInfo.InvariantCulture)}",
            $"modules installed: {statuses.Count}",
            $"modules enabled: {enabled}",
            $"modules disabled: {disabled}",
            $"modules other status: {statuses.Count - enabled - disabled}",
        };

        return AdminOperationResult.Ok(string.Join('\n', lines));
    }

    /// <summary>
    /// Time since this process (the core) started. <see cref="Environment.TickCount64"/> is the
    /// machine's uptime, not the core's, so it must never be reported as the service uptime.
    /// </summary>
    private static TimeSpan GetProcessUptime()
    {
        try
        {
            var startedAt = Process.GetCurrentProcess().StartTime.ToUniversalTime();
            var uptime = DateTime.UtcNow - startedAt;
            return uptime < TimeSpan.Zero ? TimeSpan.Zero : uptime;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // The OS would not report the start time: fall back to when this type was first used.
            var fallback = TimeSpan.FromMilliseconds(Environment.TickCount64 - FallbackStartedAtMilliseconds);
            return fallback < TimeSpan.Zero ? TimeSpan.Zero : fallback;
        }
    }

    private static AdminOperationResult ModuleNotFound(string moduleId)
        => AdminOperationResult.Error(
            AdminOperationResult.NotFound,
            $"Module '{moduleId}' is not installed.");
}
