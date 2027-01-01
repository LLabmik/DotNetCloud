using System.Diagnostics;
using System.Text;
using DotNetCloud.Admin.Operations;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Services;
using DotNetCloud.Modules.Files.Data;
using DotNetCloud.Modules.Files.Data.Services;
using DotNetCloud.Modules.Files.Models;
using DotNetCloud.Modules.Files.Options;
using DotNetCloud.Modules.Files.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DotNetCloud.Core.Server.Services;

/// <summary>
/// Core-host execution for the extended administration operations that need services the
/// shared <see cref="AdminOperationsService"/> library does not reference: module data stores,
/// the Files default-content template and backups. Every operation runs in-process — no shell,
/// no process spawn and no path arguments.
/// </summary>
internal static class CoreAdminExtendedOperations
{
    private const string CoreSettingsModule = "dotnetcloud.core";

    /// <summary>Whether the operation is handled here rather than by the shared engine.</summary>
    /// <param name="operation">The requested operation name.</param>
    /// <returns><see langword="true"/> when this class executes the operation.</returns>
    public static bool Handles(string? operation) => operation is
        AdminOperationNames.DatastoreStatus
        or AdminOperationNames.DatastoreProvision
        or AdminOperationNames.DatastoreRotate
        or AdminOperationNames.DefaultContentStatus
        or AdminOperationNames.DefaultContentValidate
        or AdminOperationNames.DefaultContentReconcile
        or AdminOperationNames.DefaultContentSeedDefaults
        or AdminOperationNames.DefaultContentSyncSeed
        or AdminOperationNames.BackupManifest
        or AdminOperationNames.BackupCreate;

    /// <summary>
    /// Validates and executes one extended operation, returning a sanitized result.
    /// </summary>
    /// <param name="services">Services resolved from a fresh scope.</param>
    /// <param name="caller">The verified administrator, used for audit correlation.</param>
    /// <param name="request">The requested operation.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The sanitized outcome.</returns>
    public static async Task<AdminOperationResult> ExecuteAsync(
        IServiceProvider services,
        CallerContext caller,
        AdminOperationRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);

        var operation = request.Operation ?? string.Empty;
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

        AdminOperationResult result;
        try
        {
            result = await DispatchAsync(services, caller, request, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            result = AdminOperationResult.Failure(
                operation,
                AdminOperationStatus.Failed,
                $"The operation did not complete within {AdminOperationLimits.Timeout.TotalSeconds:0} seconds.");
        }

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

    private static Task<AdminOperationResult> DispatchAsync(
        IServiceProvider services,
        CallerContext caller,
        AdminOperationRequest request,
        CancellationToken cancellationToken) =>
        request.Operation switch
        {
            AdminOperationNames.DatastoreStatus => GetDataStoreStatusAsync(services, request, cancellationToken),
            AdminOperationNames.DatastoreProvision => ProvisionDataStoreAsync(services, request, cancellationToken),
            AdminOperationNames.DatastoreRotate => RotateDataStoreCredentialsAsync(services, request, cancellationToken),
            AdminOperationNames.DefaultContentStatus => GetDefaultContentStatusAsync(services, request, cancellationToken),
            AdminOperationNames.DefaultContentValidate => ValidateDefaultContentAsync(services, request, cancellationToken),
            AdminOperationNames.DefaultContentReconcile => ReconcileDefaultContentAsync(services, caller, request, cancellationToken),
            AdminOperationNames.DefaultContentSeedDefaults => SeedDefaultFoldersAsync(services, request, cancellationToken),
            AdminOperationNames.DefaultContentSyncSeed => SyncPackagedSeedAsync(services, request, cancellationToken),
            AdminOperationNames.BackupManifest => GetBackupManifestAsync(services, request, cancellationToken),
            AdminOperationNames.BackupCreate => StartBackupAsync(services, request, cancellationToken),
            _ => Task.FromResult(AdminOperationResult.Denied(
                request.Operation,
                AdminOperationStatus.Refused,
                "That administration operation is not allowed."))
        };

    // ── data stores ─────────────────────────────────────────

    private static async Task<AdminOperationResult> GetDataStoreStatusAsync(
        IServiceProvider services,
        AdminOperationRequest request,
        CancellationToken cancellationToken)
    {
        var db = services.GetRequiredService<CoreDbContext>();
        var provisioning = services.GetService<IModuleDataStoreProvisioningService>();

        var stores = await db.ModuleDataStores
            .AsNoTracking()
            .OrderBy(store => store.ModuleId)
            .ToListAsync(cancellationToken);

        if (stores.Count == 0)
        {
            return AdminOperationResult.Success(request.Operation, "No isolated module data stores are provisioned.");
        }

        var output = new StringBuilder();
        foreach (var store in stores)
        {
            output.Append(store.ModuleId)
                .Append(" | provider=").Append(store.Provider)
                .Append(" | schema=").Append(store.SchemaName)
                .Append(" | principal=").Append(store.PrincipalName)
                .Append(" | status=").Append(store.Status)
                .Append(" | updated=").AppendLine(store.UpdatedAtUtc.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture));

            if (!string.IsNullOrEmpty(store.EncryptedConnectionString)
                && provisioning is not null
                && await provisioning.GetConnectionStringAsync(store.ModuleId, cancellationToken) is null)
            {
                output.AppendLine("  credentials: cannot be decrypted with the current key ring");
            }

            if (!string.IsNullOrWhiteSpace(store.LastError))
            {
                output.Append("  lastError: ").AppendLine(store.LastError);
            }
        }

        output.Append("Total: ").Append(stores.Count).Append(" data store(s)");
        return AdminOperationResult.Success(request.Operation, output.ToString());
    }

    private static async Task<AdminOperationResult> ProvisionDataStoreAsync(
        IServiceProvider services,
        AdminOperationRequest request,
        CancellationToken cancellationToken)
    {
        var moduleId = request.ModuleId!;
        var provisioning = services.GetService<IModuleDataStoreProvisioningService>();
        if (provisioning is null)
        {
            return AdminOperationResult.Failure(
                request.Operation,
                AdminOperationStatus.Failed,
                "Data store provisioning is unavailable in this host.");
        }

        var result = await provisioning.EnsureProvisionedAsync(moduleId, null, cancellationToken);
        return result.Success
            ? AdminOperationResult.Success(
                request.Operation,
                $"Provisioned data store for {moduleId}: schema={result.SchemaName}, principal={result.PrincipalName}.")
            : AdminOperationResult.Failure(
                request.Operation,
                AdminOperationStatus.Failed,
                result.Error ?? $"Provisioning the data store for {moduleId} failed.");
    }

    private static async Task<AdminOperationResult> RotateDataStoreCredentialsAsync(
        IServiceProvider services,
        AdminOperationRequest request,
        CancellationToken cancellationToken)
    {
        var moduleId = request.ModuleId!;
        var provisioning = services.GetService<IModuleDataStoreProvisioningService>();
        if (provisioning is null)
        {
            return AdminOperationResult.Failure(
                request.Operation,
                AdminOperationStatus.Failed,
                "Data store provisioning is unavailable in this host.");
        }

        var result = await provisioning.RotateCredentialsAsync(moduleId, null, cancellationToken);
        return result.Success
            ? AdminOperationResult.Success(
                request.Operation,
                $"Rotated credentials for {moduleId}: schema={result.SchemaName}, principal={result.PrincipalName}.")
            : AdminOperationResult.Failure(
                request.Operation,
                AdminOperationStatus.Failed,
                result.Error ?? $"Rotating the credentials for {moduleId} failed.");
    }

    // ── default user content ────────────────────────────────

    private static async Task<AdminOperationResult> GetDefaultContentStatusAsync(
        IServiceProvider services,
        AdminOperationRequest request,
        CancellationToken cancellationToken)
    {
        var store = services.GetService<DefaultUserContentStore>();
        var settings = services.GetService<IDefaultUserContentSettingsProvider>();
        var filesDb = services.GetService<FilesDbContext>();
        if (store is null || settings is null || filesDb is null)
        {
            return AdminOperationResult.Failure(
                request.Operation,
                AdminOperationStatus.Failed,
                "Default user content is unavailable in this host.");
        }

        var options = await settings.GetAsync(cancellationToken);
        var validation = await store.ValidateAsync(options, cancellationToken);
        var manifest = validation.Manifest;

        var rows = await filesDb.UserContentProvisioning
            .AsNoTracking()
            .ToListAsync(cancellationToken);
        var completed = rows.Count(row => row.Status == UserContentProvisioningStatus.Completed);
        var failed = rows.Count(row => row.Status == UserContentProvisioningStatus.Failed);

        var output = new StringBuilder();
        output.Append("Enabled: ").AppendLine(options.Enabled ? "yes" : "no");
        output.Append("Template: ").AppendLine(manifest.RootPath);
        output.Append("Exists: ").AppendLine(validation.RootExists ? "yes" : "no");
        output.Append("Readable: ").AppendLine(validation.Readable ? "yes" : "no");
        output.Append("Contents: ").Append(manifest.FolderCount).Append(" folder(s), ")
            .Append(manifest.FileCount).Append(" file(s), ").AppendLine($"{manifest.TotalBytes} byte(s)");
        output.Append("Issues: ").AppendLine(validation.Issues.Count.ToString());
        output.Append("Users tracked: ").Append(rows.Count).Append(" (").Append(completed)
            .Append(" completed, ").Append(failed).AppendLine(" failed)");
        output.Append("Pending: ").Append(rows.Sum(row => row.PendingUpdates)).Append(" update(s), ")
            .Append(rows.Sum(row => row.PendingDeletions)).AppendLine(" deletion(s)");

        return AdminOperationResult.Success(request.Operation, output.ToString().TrimEnd());
    }

    private static async Task<AdminOperationResult> ValidateDefaultContentAsync(
        IServiceProvider services,
        AdminOperationRequest request,
        CancellationToken cancellationToken)
    {
        var store = services.GetService<DefaultUserContentStore>();
        var settings = services.GetService<IDefaultUserContentSettingsProvider>();
        if (store is null || settings is null)
        {
            return AdminOperationResult.Failure(
                request.Operation,
                AdminOperationStatus.Failed,
                "Default user content is unavailable in this host.");
        }

        var options = await settings.GetAsync(cancellationToken);
        var validation = await store.ValidateAsync(options, cancellationToken);

        var output = new StringBuilder();
        output.Append("Template: ").AppendLine(validation.RootPath);
        output.Append("Valid: ").AppendLine(validation.IsValid ? "yes" : "no");

        if (validation.Issues.Count == 0)
        {
            output.AppendLine("No issues found.");
        }
        else
        {
            foreach (var issue in validation.Issues)
            {
                output.Append('[').Append(issue.Severity).Append("] ")
                    .Append(issue.RelativePath).Append(": ")
                    .AppendLine(issue.Message);
            }
        }

        return AdminOperationResult.Success(request.Operation, output.ToString().TrimEnd());
    }

    private static async Task<AdminOperationResult> ReconcileDefaultContentAsync(
        IServiceProvider services,
        CallerContext caller,
        AdminOperationRequest request,
        CancellationToken cancellationToken)
    {
        var admin = services.GetService<DefaultUserContentAdminService>();
        if (admin is null)
        {
            return AdminOperationResult.Failure(
                request.Operation,
                AdminOperationStatus.Failed,
                "Default user content is unavailable in this host.");
        }

        // The assistant path is additive-only: it never replaces unmodified copies of edited
        // template files, overwrites user-modified copies, or deletes anything.
        var result = await admin.ReconcileAsync(
            publishUpdates: false,
            overwriteModified: false,
            confirmDeletions: false,
            confirmOverwrites: false,
            dryRun: false,
            caller: caller,
            cancellationToken: cancellationToken);

        var output = new StringBuilder();
        output.Append("Adds: ").AppendLine(result.Adds.ToString());
        output.Append("Updates: ").AppendLine(result.Updates.ToString());
        output.Append("Overwrites: ").AppendLine(result.Overwrites.ToString());
        output.Append("Deletes: ").AppendLine(result.Deletes.ToString());
        output.Append("Users queued: ").AppendLine(result.UsersQueued.ToString());
        output.Append("Users processed: ").AppendLine(result.UsersProcessed.ToString());
        if (!string.IsNullOrWhiteSpace(result.Reason))
        {
            output.Append("Note: ").AppendLine(result.Reason);
        }

        return AdminOperationResult.Success(request.Operation, output.ToString().TrimEnd());
    }

    private static async Task<AdminOperationResult> SeedDefaultFoldersAsync(
        IServiceProvider services,
        AdminOperationRequest request,
        CancellationToken cancellationToken)
    {
        var store = services.GetService<DefaultUserContentStore>();
        var settings = services.GetService<IDefaultUserContentSettingsProvider>();
        if (store is null || settings is null)
        {
            return AdminOperationResult.Failure(
                request.Operation,
                AdminOperationStatus.Failed,
                "Default user content is unavailable in this host.");
        }

        var options = await settings.GetAsync(cancellationToken);
        var created = await store.SeedDefaultFoldersAsync(options, cancellationToken);
        return AdminOperationResult.Success(request.Operation, $"Created {created} stock folder(s) in the template.");
    }

    private static async Task<AdminOperationResult> SyncPackagedSeedAsync(
        IServiceProvider services,
        AdminOperationRequest request,
        CancellationToken cancellationToken)
    {
        var settings = services.GetService<IDefaultUserContentSettingsProvider>();
        if (settings is null)
        {
            return AdminOperationResult.Failure(
                request.Operation,
                AdminOperationStatus.Failed,
                "Default user content is unavailable in this host.");
        }

        var environment = services.GetService<IHostEnvironment>();
        var seedRoot = FindPackagedSeed(environment?.ContentRootPath);
        if (seedRoot is null)
        {
            return AdminOperationResult.Failure(
                request.Operation,
                AdminOperationStatus.NotFound,
                "Packaged seed tree not found (expected 'seed/default-user-content' next to the server binaries).");
        }

        var options = await settings.GetAsync(cancellationToken);
        var root = DefaultUserContentStore.ResolveRootPath(options);
        Directory.CreateDirectory(root);

        var copied = 0;
        foreach (var source in Directory.EnumerateFiles(seedRoot, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(seedRoot, source);
            var destination = Path.GetFullPath(Path.Combine(root, relative));
            if (!destination.StartsWith(Path.GetFullPath(root), StringComparison.Ordinal))
            {
                continue;
            }

            if (File.Exists(destination))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination);
            copied++;
        }

        return AdminOperationResult.Success(
            request.Operation,
            $"Copied {copied} seed file(s) into the template (additive only).");
    }

    private static string? FindPackagedSeed(string? contentRoot)
    {
        var candidates = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(contentRoot))
        {
            candidates.Add(Path.Combine(contentRoot, "seed", "default-user-content"));
        }

        candidates.Add(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "seed", "default-user-content")));

        var installDir = Environment.GetEnvironmentVariable("DOTNETCLOUD_INSTALL_DIR");
        if (!string.IsNullOrWhiteSpace(installDir))
        {
            candidates.Add(Path.Combine(installDir, "seed", "default-user-content"));
        }

        return candidates.FirstOrDefault(Directory.Exists);
    }

    // ── backups ─────────────────────────────────────────────

    private static async Task<AdminOperationResult> GetBackupManifestAsync(
        IServiceProvider services,
        AdminOperationRequest request,
        CancellationToken cancellationToken)
    {
        var runner = services.GetService<BackupJobRunner>();
        var status = runner is not null
            ? runner.GetStatus()
            : services.GetService<IBackupService>() is { } backup
                ? await backup.GetStatusAsync(cancellationToken)
                : null;

        if (status is null)
        {
            return AdminOperationResult.Failure(
                request.Operation,
                AdminOperationStatus.Failed,
                "Backup status is unavailable in this host.");
        }

        var output = new StringBuilder();
        output.Append("Running: ").AppendLine(status.IsRunning ? "yes" : "no");
        if (!string.IsNullOrWhiteSpace(status.Phase))
        {
            output.Append("Phase: ").AppendLine(status.Phase);
        }

        if (status.LastBackupTime is { } lastTime)
        {
            output.Append("Last backup: ").Append(lastTime.ToString("u", System.Globalization.CultureInfo.InvariantCulture))
                .Append(status.LastBackupSuccess switch
                {
                    true => " (succeeded)",
                    false => " (failed)",
                    null => string.Empty
                })
                .AppendLine();
        }
        else
        {
            output.AppendLine("Last backup: none recorded");
        }

        if (!string.IsNullOrWhiteSpace(status.LastBackupPath))
        {
            output.Append("Archive: ").AppendLine(status.LastBackupPath);
        }

        if (status.LastBackupSizeBytes is { } size)
        {
            output.Append("Size: ").AppendLine($"{size} byte(s)");
        }

        if (status.LastBackupFileCount is { } files)
        {
            output.Append("Files: ").AppendLine(files.ToString());
        }

        if (!string.IsNullOrWhiteSpace(status.LastError))
        {
            output.Append("Last error: ").AppendLine(status.LastError);
        }

        return AdminOperationResult.Success(request.Operation, output.ToString().TrimEnd());
    }

    private static async Task<AdminOperationResult> StartBackupAsync(
        IServiceProvider services,
        AdminOperationRequest request,
        CancellationToken cancellationToken)
    {
        var runner = services.GetService<BackupJobRunner>();
        if (runner is null)
        {
            return AdminOperationResult.Failure(
                request.Operation,
                AdminOperationStatus.Failed,
                "The backup job runner is unavailable in this host.");
        }

        var settingsService = services.GetService<IAdminSettingsService>();
        IReadOnlyList<SystemSettingDto> settings = settingsService is null
            ? []
            : await settingsService.ListSettingsAsync(CoreSettingsModule);
        var options = BuildBackupOptions(settings);

        if (!runner.TryStart(options, outputPath: null, out var error))
        {
            return AdminOperationResult.Failure(
                request.Operation,
                AdminOperationStatus.Failed,
                error ?? "The backup could not be started.");
        }

        return AdminOperationResult.Success(
            request.Operation,
            "Backup started in the background. It writes to the configured backup directory; " +
            "call backup.manifest for progress and the result.");
    }

    private static BackupOptions BuildBackupOptions(IReadOnlyList<SystemSettingDto> settings)
    {
        var options = new BackupOptions();
        foreach (var setting in settings)
        {
            switch (setting.Key)
            {
                case "Backup:IncludeDatabase":
                    options.IncludeDatabaseDump = bool.TryParse(setting.Value, out var includeDb) ? includeDb : true;
                    break;
                case "Backup:IncludeFileStorage":
                    options.IncludeFileStorage = bool.TryParse(setting.Value, out var includeFiles) ? includeFiles : true;
                    break;
                case "Backup:IncludeModuleData":
                    options.IncludeModuleData = bool.TryParse(setting.Value, out var includeModules) ? includeModules : true;
                    break;
                case "Backup:Directory":
                    options.BackupDirectory = setting.Value;
                    break;
                case "Backup:Compression":
                    options.Compression = setting.Value;
                    break;
            }
        }

        return options;
    }
}
