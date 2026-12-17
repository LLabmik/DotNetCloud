using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Modules;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.Store;
using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.Core.Services;
using DotNetCloud.ModulePackaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DotNetCloud.Core.Server.Services;

/// <summary>
/// Creates and restores backup archives of the DotNetCloud instance.
/// Includes configuration, data directories, and optional database dumps.
/// </summary>
public sealed class BackupService : DotNetCloud.Core.Services.IBackupService
{
    private readonly ILogger<BackupService> _logger;
    private readonly IConfiguration _configuration;
    private readonly IDatabaseBackupTool _databaseBackupTool;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptions<ProcessSupervisorOptions> _supervisorOptions;
    private static readonly SemaphoreSlim _backupLock = new(1, 1);

    // Simple in-memory tracking of last backup status
    private static BackupStatusInfo? s_lastStatus;

    /// <summary>
    /// Initializes a new instance of the <see cref="BackupService"/> class.
    /// </summary>
    /// <param name="logger">Logger for backup progress and failures.</param>
    /// <param name="configuration">Configuration used to resolve provider, connection string and data directory.</param>
    /// <param name="databaseBackupTool">Provider-native tool used for database dumps and restores.</param>
    /// <param name="scopeFactory">Creates the scope used to re-verify restored store modules.</param>
    /// <param name="supervisorOptions">Supervisor options, used to resolve the modules directory.</param>
    public BackupService(
        ILogger<BackupService> logger,
        IConfiguration configuration,
        IDatabaseBackupTool databaseBackupTool,
        IServiceScopeFactory scopeFactory,
        IOptions<ProcessSupervisorOptions> supervisorOptions)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _databaseBackupTool = databaseBackupTool ?? throw new ArgumentNullException(nameof(databaseBackupTool));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _supervisorOptions = supervisorOptions ?? throw new ArgumentNullException(nameof(supervisorOptions));
    }

    /// <inheritdoc />
    public async Task<BackupResult> CreateBackupAsync(
        string? outputPath = null,
        BackupOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (!await _backupLock.WaitAsync(0, cancellationToken))
        {
            return new BackupResult
            {
                Success = false,
                ErrorMessage = "A backup is already in progress.",
            };
        }

        var sw = Stopwatch.StartNew();
        try
        {
            options ??= new BackupOptions();
            return await CreateBackupInternalAsync(outputPath, options, cancellationToken);
        }
        finally
        {
            sw.Stop();
            _backupLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<BackupResult> RestoreBackupAsync(
        string filePath,
        RestoreOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath))
        {
            return new BackupResult
            {
                Success = false,
                ErrorMessage = $"Backup file not found: {filePath}",
            };
        }

        // Every archive this project writes has a .sha256 sidecar. Refuse to overwrite live config
        // and data from an archive that does not match it (truncated copy, bit rot, tampering).
        // A missing sidecar is not "verified": old or hand-copied archives must be restored with
        // the CLI, which explains how to supply the expected hash.
        var checksumSidecar = filePath + ".sha256";
        if (!File.Exists(checksumSidecar))
        {
            return new BackupResult
            {
                Success = false,
                ErrorMessage = "Backup archive has no .sha256 checksum file; restore aborted. "
                    + "Restore only an archive whose checksum sidecar is present.",
            };
        }

        {
            var expected = (await File.ReadAllTextAsync(checksumSidecar, cancellationToken))
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault();
            var actual = await DotNetCloud.ModulePackaging.DeterministicPackageWriter
                .ComputeSha256Async(filePath, cancellationToken);

            if (string.IsNullOrWhiteSpace(expected)
                || !string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
            {
                return new BackupResult
                {
                    Success = false,
                    ErrorMessage = "Backup archive checksum does not match its .sha256 file; restore aborted.",
                };
            }
        }

        options ??= new RestoreOptions();
        // A unique staging directory per run: reusing <archive>/.restore-temp let a killed restore
        // leave files behind that the next restore copied into the live tree.
        var restoreDir = Path.Combine(Path.GetTempPath(), "dnc-restore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(restoreDir);

        try
        {
            _logger.LogInformation("Restoring from backup: {FilePath}", LogSanitizer.Sanitize(filePath));

            // Extract archive
            ZipFile.ExtractToDirectory(filePath, restoreDir, overwriteFiles: true);

            // Restore configuration to the live configuration directory.
            var configDir = Path.Combine(restoreDir, "config");
            var failedConfigFiles = new List<string>();
            if (Directory.Exists(configDir))
            {
                var destinationRoot = ResolveConfigDirectory();
                foreach (var file in Directory.GetFiles(configDir, "*", SearchOption.AllDirectories))
                {
                    var relativePath = Path.GetRelativePath(configDir, file);
                    if (relativePath.Equals("database-info.txt", StringComparison.OrdinalIgnoreCase))
                        continue;

                    try
                    {
                        var targetPath = Path.Combine(destinationRoot, relativePath);
                        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                        File.Copy(file, targetPath, overwrite: true);
                        _logger.LogInformation("Restored config file: {File}", relativePath);
                    }
                    catch (Exception ex)
                    {
                        // The hardened service unit can read /etc/dotnetcloud but cannot always write
                        // root-owned files. Full system restore is the CLI's job — but the caller must
                        // not be told the restore succeeded with last week's config still in place.
                        _logger.LogWarning(ex, "Could not restore config file: {File}", relativePath);
                        failedConfigFiles.Add(relativePath);
                    }
                }
            }

            // Restore data files
            var dataDir = Path.Combine(restoreDir, "data");
            if (Directory.Exists(dataDir))
            {
                if (string.IsNullOrWhiteSpace(options.DataDirectory))
                {
                    return new BackupResult
                    {
                        Success = false,
                        ErrorMessage = "RestoreOptions.DataDirectory is required to restore the data directory.",
                    };
                }

                CopyDirectory(dataDir, options.DataDirectory);
                _logger.LogInformation("Restored data directory to {DataDirectory}", options.DataDirectory);
            }

            // Restore database dump if present and requested
            var restoredDatabase = false;
            var dumpFile = Path.Combine(restoreDir, "database.sql");
            if (options.RestoreDatabase && File.Exists(dumpFile))
            {
                options.DatabaseProvider ??= ResolveConfiguredDatabaseProvider();
                options.ConnectionString ??= ResolveConfiguredConnectionString();
                await _databaseBackupTool.RestoreDumpAsync(
                    options.DatabaseProvider ?? string.Empty,
                    options.ConnectionString,
                    dumpFile,
                    cancellationToken);
                restoredDatabase = true;
            }

            // S-15: a restored data directory is an unverified module-install path. Store-tier
            // modules are held back and re-checked against their receipts before anything starts.
            if (restoredDatabase)
            {
                await ReverifyRestoredStoreModulesAsync(cancellationToken);
            }

            _logger.LogInformation("Restore completed successfully from: {FilePath}", LogSanitizer.Sanitize(filePath));

            if (failedConfigFiles.Count > 0)
            {
                return new BackupResult
                {
                    Success = false,
                    FilePath = filePath,
                    ErrorMessage =
                        $"Data and database were restored, but {failedConfigFiles.Count} configuration " +
                        $"file(s) could not be written and still hold their previous contents: " +
                        string.Join(", ", failedConfigFiles),
                };
            }

            return new BackupResult
            {
                Success = true,
                FilePath = filePath,
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Restore failed from: {FilePath}", LogSanitizer.Sanitize(filePath));
            return new BackupResult
            {
                Success = false,
                ErrorMessage = ex.Message,
            };
        }
        finally
        {
            if (Directory.Exists(restoreDir))
            {
                try
                { Directory.Delete(restoreDir, recursive: true); }
                catch { /* best effort */ }
            }
        }
    }

    /// <inheritdoc />
    public Task<BackupStatusInfo> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var isRunning = _backupLock.CurrentCount == 0;
        return Task.FromResult(new BackupStatusInfo
        {
            IsRunning = isRunning,
            LastBackupTime = s_lastStatus?.LastBackupTime,
            LastBackupSuccess = s_lastStatus?.LastBackupSuccess,
            LastBackupPath = s_lastStatus?.LastBackupPath,
            LastBackupSizeBytes = s_lastStatus?.LastBackupSizeBytes,
            LastBackupFileCount = s_lastStatus?.LastBackupFileCount,
        });
    }

    // -----------------------------------------------------------------------
    // Internal implementation
    // -----------------------------------------------------------------------

    /// <summary>
    /// Holds every restored store-tier module back and re-verifies it against its install receipt and
    /// retained package before it may start (S-15, D4).
    /// </summary>
    /// <remarks>
    /// A restore copies module binaries back and rewrites <c>InstalledModules</c>, which is a complete
    /// bypass of the signing chain: a tampered, stale or third-party backup could reintroduce a yanked
    /// version or a revoked key's build. Rows are set to <see cref="ModuleInstallStatus.Disabled"/>
    /// first (the supervisor starts <c>RestartPending</c> rows), then only modules whose retained
    /// package still verifies are promoted back to <c>RestartPending</c>.
    /// </remarks>
    private async Task ReverifyRestoredStoreModulesAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var installer = scope.ServiceProvider.GetRequiredService<IModulePackageInstaller>();
        var layout = new ModuleInstallLayout(_supervisorOptions.Value);

        var storeModules = await dbContext.InstalledModules
            .AsTracking()
            .Where(module => module.TrustTier == ModuleTrustTier.Store)
            .ToListAsync(cancellationToken);

        if (storeModules.Count == 0)
        {
            return;
        }

        foreach (var module in storeModules)
        {
            module.Status = ModuleInstallStatus.Disabled;
            module.UpdatedAt = DateTime.UtcNow;
        }

        // Persist the safe default before any verification so a crash mid-pass cannot start them.
        await dbContext.SaveChangesAsync(cancellationToken);

        var verifiedCount = 0;

        foreach (var module in storeModules)
        {
            var (verified, reason) = await TryVerifyRestoredModuleAsync(
                layout, installer, module, cancellationToken);

            if (verified)
            {
                verifiedCount++;
                module.Status = ModuleInstallStatus.RestartPending;
                module.UpdatedAt = DateTime.UtcNow;

                _logger.LogInformation(
                    "Restored store module {ModuleId} {Version} re-verified; it will start.",
                    module.ModuleId, module.Version);
            }
            else
            {
                module.Status = ModuleInstallStatus.Disabled;
                module.SandboxStatus = ModuleSandboxStatus.Error;
                module.UpdatedAt = DateTime.UtcNow;

                _logger.LogWarning(
                    "Restored store module {ModuleId} {Version} was not re-verified and stays stopped: {Reason}. "
                    + "Reinstall it from the store to start it again.",
                    module.ModuleId, module.Version, reason);
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "{VerifiedCount} of {TotalCount} restored store module(s) re-verified.",
            verifiedCount, storeModules.Count);
    }

    private static async Task<(bool Verified, string Reason)> TryVerifyRestoredModuleAsync(
        ModuleInstallLayout layout,
        IModulePackageInstaller installer,
        InstalledModule module,
        CancellationToken cancellationToken)
    {
        string moduleDirectory;

        try
        {
            moduleDirectory = layout.GetModuleDirectory(module.ModuleId);
        }
        catch (ModulePackageException ex)
        {
            return (false, ex.Message);
        }

        var receiptPath = Path.Combine(moduleDirectory, ModulePackageInstaller.ReceiptFileName);
        if (!File.Exists(receiptPath))
        {
            return (false, "the restored module has no install receipt");
        }

        bool unverified;
        string? receiptSha256;

        try
        {
            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(receiptPath, cancellationToken));
            var root = document.RootElement;

            unverified = root.TryGetProperty("unverified", out var unverifiedElement)
                && unverifiedElement.ValueKind == JsonValueKind.True;
            receiptSha256 = root.TryGetProperty("sha256", out var shaElement)
                && shaElement.ValueKind == JsonValueKind.String
                    ? shaElement.GetString()
                    : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return (false, "the install receipt is unreadable");
        }

        if (unverified)
        {
            return (false, "the install was explicitly unverified");
        }

        var retained = ModuleRetainedPackages.Find(layout, module.ModuleId, module.Version);
        if (retained is null)
        {
            return (false, "the verified package is not present in the restored data");
        }

        var review = await installer.InspectAsync(
            retained.Value.PackagePath, retained.Value.SignaturePath, cancellationToken);

        if (!review.IsSignedByTrustedKey)
        {
            return (false, "the package signature no longer verifies (revoked, expired or untrusted key)");
        }

        if (!string.IsNullOrWhiteSpace(receiptSha256)
            && !string.Equals(review.Sha256, receiptSha256, StringComparison.OrdinalIgnoreCase))
        {
            return (false, "the package bytes do not match the install receipt");
        }

        if (!string.IsNullOrWhiteSpace(module.SignedByKeyId)
            && !string.Equals(module.SignedByKeyId, review.KeyId, StringComparison.Ordinal))
        {
            return (false, "the retained package was signed by a different key than the install record");
        }

        return (true, "verified");
    }

    private async Task<BackupResult> CreateBackupInternalAsync(
        string? outputPath,
        BackupOptions options,
        CancellationToken cancellationToken)
    {
        var backupDir = string.IsNullOrWhiteSpace(options.BackupDirectory)
            ? ResolveDefaultBackupDirectory()
            : options.BackupDirectory;
        Directory.CreateDirectory(backupDir);
        if (!OperatingSystem.IsWindows())
        {
            // The archive contains the database password, TLS private key and API tokens.
            try
            {
                File.SetUnixFileMode(backupDir,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not restrict permissions on the backup directory.");
            }
        }

        var timestamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        var backupFileName = $"dotnetcloud-backup-{timestamp}.zip";

        // Canonicalize first so "."/".." segments and alternative separators cannot slip past
        // the containment check below.
        var backupPath = Path.GetFullPath(outputPath ?? Path.Combine(backupDir, backupFileName));

        // Security: the archive must stay inside the configured backup directory. The test is a
        // boolean helper rather than an inline prefix comparison because static analysis only
        // recognises a boolean guard on the path as a traversal barrier. Every later use of
        // `backupPath` (`backupPath + ".sha256"`, the checksum helper, the cleanup list) is
        // dominated by this guard, so the canonical value is validated exactly once.
        var fullBackupDir = Path.GetFullPath(backupDir);
        if (!IsWithinDirectory(backupPath, fullBackupDir))
        {
            throw new UnauthorizedAccessException(
                "The backup path must be within the configured backup directory.");
        }

        _logger.LogInformation("Starting backup to: {BackupPath}", LogSanitizer.Sanitize(backupPath));

        var dbDumpPath = Path.Combine(backupDir, $"dotnetcloud-db-{timestamp}.sql");
        var createdDbDump = false;

        // The admin/scheduled path does not supply provider/connection details, so resolve them from
        // configuration. Without this the dump silently never runs.
        var databaseProvider = options.DatabaseProvider ?? ResolveConfiguredDatabaseProvider();
        var connectionString = options.ConnectionString ?? ResolveConfiguredConnectionString();

        // Neither the admin API nor the scheduled service passes a data directory. Resolve it here so
        // an "everything needed for restore" backup actually contains the data.
        var dataDirectory = string.IsNullOrWhiteSpace(options.DataDirectory)
            ? ResolveConfiguredDataDirectory()
            : options.DataDirectory;
        var includeData = Directory.Exists(dataDirectory)
            && (options.IncludeFileStorage || options.IncludeModuleData);

        var compression = BackupCompression.Parse(options.Compression);
        options.Progress?.Invoke(new BackupProgress("starting", 0, 0, 0, 0));

        try
        {
            // Step 1: Database dump. A backup that cannot restore the database is not a backup, so a
            // failed dump aborts the run instead of producing a misleading file-only archive.
            if (options.IncludeDatabaseDump)
            {
                options.Progress?.Invoke(new BackupProgress("database", 0, 0, 0, 0));
                if (string.IsNullOrWhiteSpace(databaseProvider))
                {
                    return new BackupResult
                    {
                        Success = false,
                        ErrorMessage = "Database provider is not configured; refusing to create a database-less backup.",
                    };
                }

                try
                {
                    await _databaseBackupTool.CreateDumpAsync(
                        databaseProvider, connectionString, dbDumpPath, cancellationToken);
                    createdDbDump = true;
                    _logger.LogInformation("Database dump created: {DumpPath}", dbDumpPath);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Database dump failed. Ensure {Tool} is installed and accessible.",
                        DatabaseBackupTool.GetDumpToolName(databaseProvider));
                    return new BackupResult
                    {
                        Success = false,
                        ErrorMessage = $"Database dump failed: {ex.Message}",
                    };
                }
            }

            // Step 2: Create zip archive
            var fileCount = 0;
            await using var zipStream = new FileStream(backupPath, FileMode.Create);
            // leaveOpen: the archive is disposed explicitly before the checksum is computed; closing
            // the stream there would make the subsequent flush fail.
            using var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true);

            // Add database dump if created
            if (createdDbDump && File.Exists(dbDumpPath))
            {
                archive.CreateEntryFromFile(dbDumpPath, "database.sql", compression);
                fileCount++;
            }

            // Add database info note
            var dbInfoEntry = archive.CreateEntry("config/database-info.txt");
            await using (var writer = new StreamWriter(dbInfoEntry.Open()))
            {
                await writer.WriteLineAsync($"Provider: {databaseProvider ?? "unknown"}");
                await writer.WriteLineAsync($"Backup Time: {DateTime.UtcNow:O}");
                await writer.WriteLineAsync($"Database Dump Included: {createdDbDump}");
                await writer.WriteLineAsync();
                await writer.WriteLineAsync("Restore: Use 'dotnetcloud restore' or your database provider's restore tool.");
            }
            fileCount++;

            // Add data directory. The backup directory and this archive are excluded: without that,
            // every backup nests all of its predecessors and a partial copy of itself.
            var dataFileCount = 0;
            var emptyDirectoryCount = 0;
            if (includeData)
            {
                var exclusions = new[]
                {
                    Path.GetFullPath(backupDir),
                    Path.GetFullPath(backupPath),
                };

                var allDataFiles = Directory.GetFiles(dataDirectory, "*", SearchOption.AllDirectories);

                // Materialize the list once so totals are known and progress can be reported.
                var filesToArchive = new List<(string Path, long Length)>();
                long dataBytesTotal = 0;
                foreach (var file in allDataFiles)
                {
                    if (IsExcludedFromArchive(file, exclusions))
                        continue;

                    long length = 0;
                    try
                    { length = new FileInfo(file).Length; }
                    catch { /* unreadable; skip the size */ }

                    filesToArchive.Add((file, length));
                    dataBytesTotal += length;
                }

                options.Progress?.Invoke(new BackupProgress("data", 0, filesToArchive.Count, 0, dataBytesTotal));

                var dataBytesProcessed = 0L;
                foreach (var (file, length) in filesToArchive)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var entryName = "data/" + Path.GetRelativePath(dataDirectory, file).Replace('\\', '/');
                    archive.CreateEntryFromFile(file, entryName, compression);
                    fileCount++;
                    dataFileCount++;
                    dataBytesProcessed += length;

                    if (dataFileCount % 25 == 0)
                    {
                        options.Progress?.Invoke(new BackupProgress(
                            "data", dataFileCount, filesToArchive.Count, dataBytesProcessed, dataBytesTotal));
                    }
                }

                options.Progress?.Invoke(new BackupProgress(
                    "data", dataFileCount, filesToArchive.Count, dataBytesProcessed, dataBytesTotal));

                // Empty directories are meaningful template content (the default-user-content folders
                // are empty until an operator adds files) and ZIP stores none implicitly.
                var emptyDirectories = Directory
                    .GetDirectories(dataDirectory, "*", SearchOption.AllDirectories)
                    .Where(dir => !IsExcludedFromArchive(dir, exclusions))
                    .Where(dir => !Directory.EnumerateFileSystemEntries(dir).Any())
                    .ToArray();

                foreach (var directory in emptyDirectories)
                {
                    var entryName = "data/"
                        + Path.GetRelativePath(dataDirectory, directory).Replace('\\', '/')
                        + "/";
                    archive.CreateEntry(entryName);
                    fileCount++;
                    emptyDirectoryCount++;
                }

                _logger.LogInformation(
                    "Data directory backed up ({Files} files, {EmptyDirectories} empty directories).",
                    dataFileCount, emptyDirectoryCount);
            }
            else
            {
                _logger.LogWarning(
                    "Data directory backup skipped: {DataDirectory} is missing or both " +
                    "IncludeFileStorage and IncludeModuleData are disabled.",
                    dataDirectory);
            }

            // System configuration outside the data directory: config.json (DB connection string),
            // env (Collabora/WOPI), TLS certificates + root CA, the systemd unit and appsettings.
            // A restore cannot start the server without the certificate config.json points at.
            var (systemFiles, systemWarnings) = CollectSystemConfigurationFiles();
            var systemEntryNames = new List<string>();
            options.Progress?.Invoke(new BackupProgress("system", dataFileCount, dataFileCount, 0, 0));
            foreach (var (source, entryName) in systemFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    archive.CreateEntryFromFile(source, entryName, compression);
                    fileCount++;
                    systemEntryNames.Add(entryName);
                }
                catch (Exception ex)
                {
                    // A backup that silently omits config.json or the TLS key is not a backup.
                    _logger.LogError(ex, "Could not add system file to backup: {Source}", source);
                    throw;
                }
            }

            _logger.LogInformation("System configuration backed up ({Count} files).", systemEntryNames.Count);

            // Machine-readable metadata (mirrors the CLI archive layout so `dotnetcloud restore` can
            // read either archive).
            var infoEntry = archive.CreateEntry("backup-info.json");
            await using (var writer = new StreamWriter(infoEntry.Open()))
            {
                await writer.WriteAsync(System.Text.Json.JsonSerializer.Serialize(new
                {
                    formatVersion = 2,
                    createdUtc = DateTime.UtcNow.ToString("O"),
                    tool = "dotnetcloud server backup",
                    databaseProvider,
                    databaseDumpIncluded = createdDbDump,
                    storageManifestIncluded = false,
                    dataDirectory,
                    configDirectory = ResolveConfigDirectory(),
                    serviceUser = ResolveServiceUser(),
                    systemEntries = systemEntryNames,
                    dataFileCount,
                    emptyDirectoryCount,
                    warnings = systemWarnings
                        .Append("The storage manifest is generated by the CLI backup only; this archive includes the " +
                                "database dump, which contains every storage path needed for a restore.")
                        .ToArray(),
                }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            }
            fileCount++;

            // Finish the archive (writes the central directory) before hashing it.
            options.Progress?.Invoke(new BackupProgress("finalizing", dataFileCount, dataFileCount, 0, 0));
            archive.Dispose();

            // Close the writing handle before reading the file back. A FileStream opened with
            // FileMode.Create holds FileShare.None, so on Windows the read below is a sharing
            // violation ("The process cannot access the file ... because it is being used by
            // another process") until this stream is disposed. The `await using` above would only
            // do it when the method returns, i.e. after the hash and the stat.
            await zipStream.DisposeAsync();

            var archiveHash = await DotNetCloud.ModulePackaging.DeterministicPackageWriter.ComputeSha256Async(backupPath, cancellationToken);
            var shaPath = backupPath + ".sha256";
            await File.WriteAllTextAsync(
                shaPath, $"{archiveHash}  {Path.GetFileName(backupPath)}{Environment.NewLine}", cancellationToken);

            if (!OperatingSystem.IsWindows())
            {
                // Never leave an archive readable by another local account.
                try
                {
                    File.SetUnixFileMode(backupPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    File.SetUnixFileMode(shaPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "Could not restrict permissions on the backup archive.");
                }
            }

            // Step 3: Determine final file size
            var fileInfo = new FileInfo(backupPath);
            fileInfo.Refresh();

            var result = new BackupResult
            {
                Success = true,
                FilePath = backupPath,
                FileCount = fileCount,
                SizeBytes = fileInfo.Length,
            };

            // Update status
            s_lastStatus = new BackupStatusInfo
            {
                IsRunning = false,
                LastBackupTime = DateTime.UtcNow,
                LastBackupSuccess = true,
                LastBackupPath = backupPath,
                LastBackupSizeBytes = fileInfo.Length,
                LastBackupFileCount = fileCount,
            };

            _logger.LogInformation("Backup completed: {BackupPath} ({FileCount} files, {Size:N0} bytes)",
                LogSanitizer.Sanitize(backupPath), fileCount, fileInfo.Length);

            return result;
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Backup was cancelled.");
            // Clean up partial archive
            if (File.Exists(backupPath))
                try
                { File.Delete(backupPath); }
                catch { /* best effort */ }

            return new BackupResult
            {
                Success = false,
                ErrorMessage = "Backup was cancelled.",
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Backup failed.");

            // Never leave a partial archive behind: it looks like a usable backup.
            foreach (var partial in new[] { backupPath, backupPath + ".sha256" })
            {
                if (File.Exists(partial))
                {
                    try
                    { File.Delete(partial); }
                    catch { /* best effort */ }
                }
            }

            return new BackupResult
            {
                Success = false,
                ErrorMessage = ex.Message,
            };
        }
        finally
        {
            // Clean up temporary database dump
            if (createdDbDump && File.Exists(dbDumpPath))
            {
                try
                { File.Delete(dbDumpPath); }
                catch { /* best effort */ }
            }
        }
    }

    /// <summary>Resolves the configured database provider from server configuration.</summary>
    private string? ResolveConfiguredDatabaseProvider()
        => _configuration["Database:Provider"]
           ?? _configuration["databaseProvider"]
           ?? _configuration["Provider"];

    /// <summary>
    /// Resolves the configured connection string. The CLI config uses the flat
    /// <c>connectionString</c> key; ASP.NET convention uses <c>ConnectionStrings:DefaultConnection</c>.
    /// </summary>
    private string? ResolveConfiguredConnectionString()
        => _configuration["connectionString"]
           ?? _configuration.GetConnectionString("DefaultConnection");

    /// <summary>Resolves the configuration directory (<c>/etc/dotnetcloud</c> on a system install).</summary>
    private static string ResolveConfigDirectory()
    {
        var configured = Environment.GetEnvironmentVariable("DOTNETCLOUD_CONFIG_DIR");
        return string.IsNullOrWhiteSpace(configured) ? "/etc/dotnetcloud" : configured;
    }

    /// <summary>
    /// Default backup directory. Under systemd the service user's home is not writable
    /// (<c>ProtectSystem=strict</c>), so default to the data directory's <c>backups</c> folder, which is
    /// listed in <c>ReadWritePaths</c> and matches the CLI default on a system install.
    /// </summary>
    private static string ResolveDefaultBackupDirectory()
    {
        var dataDirectory = Environment.GetEnvironmentVariable("DOTNETCLOUD_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(dataDirectory))
            return Path.Combine(dataDirectory, "backups");

        if (OperatingSystem.IsWindows())
        {
            // ProgramData is writable by the service account and survives a reinstall of the binary.
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "DotNetCloud", "backups");
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".config", "dotnetcloud", "backups");
    }

    /// <summary>Resolves the data directory (<c>DOTNETCLOUD_DATA_DIR</c>).</summary>
    private static string ResolveConfiguredDataDirectory()
    {
        var configured = Environment.GetEnvironmentVariable("DOTNETCLOUD_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(configured))
            return configured;

        return OperatingSystem.IsWindows()
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "DotNetCloud", "data")
            : "/var/lib/dotnetcloud";
    }

    /// <summary>Account that owns the restored data directory.</summary>
    private static string ResolveServiceUser()
        => Environment.GetEnvironmentVariable("DOTNETCLOUD_SERVICE_USER") ?? "dotnetcloud";

    /// <summary>Comparison used for filesystem path checks on the current platform.</summary>
    private static StringComparison PathComparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="candidatePath"/> is
    /// <paramref name="rootDirectory"/> itself or lives beneath it.
    /// </summary>
    /// <param name="candidatePath">The path to check; canonicalized before comparison.</param>
    /// <param name="rootDirectory">The directory the path must stay within.</param>
    /// <returns><see langword="true"/> when the path is contained by the root.</returns>
    private static bool IsWithinDirectory(string candidatePath, string rootDirectory)
    {
        var root = Path.GetFullPath(rootDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var candidate = Path.GetFullPath(candidatePath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (candidate.Equals(root, PathComparison))
        {
            return true;
        }

        // A separator must follow the root, so a sibling such as "/data/backups-evil" is rejected.
        return candidate.StartsWith(root + Path.DirectorySeparatorChar, PathComparison);
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="path"/> is one of the excluded paths or
    /// lives beneath one of them. A sibling that merely shares a name prefix is not excluded.
    /// </summary>
    private static bool IsExcludedFromArchive(string path, IReadOnlyList<string> exclusions)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        var candidate = Path.GetFullPath(path);
        foreach (var exclusion in exclusions)
        {
            if (candidate.Equals(exclusion, comparison))
                return true;

            if (candidate.StartsWith(exclusion + Path.DirectorySeparatorChar, comparison))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Enumerates the system files (configuration, certificates, systemd unit, CLI wrapper, Collabora
    /// config, appsettings) that must travel with the data directory for a cold restore. Files the
    /// service account cannot read are reported as warnings instead of failing the backup.
    /// </summary>
    private static (IReadOnlyList<(string Source, string EntryName)> Entries, IReadOnlyList<string> Warnings)
        CollectSystemConfigurationFiles()
    {
        var configDirectory = ResolveConfigDirectory();
        var installDirectory = Environment.GetEnvironmentVariable("DOTNETCLOUD_INSTALL_DIR")
            ?? (OperatingSystem.IsWindows()
                ? AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)
                : "/opt/dotnetcloud");
        var coolwsdDirectory = "/etc/coolwsd";

        var candidates = new List<(string Source, string EntryName)>
        {
            (Path.Combine(configDirectory, "config.json"), "config/config.json"),
            (Path.Combine(configDirectory, "env"), "config/env"),
            (Path.Combine(installDirectory, "appsettings.json"), "opt/appsettings.json"),
            (Path.Combine(installDirectory, "appsettings.Development.json"), "opt/appsettings.Development.json"),
            (Path.Combine(installDirectory, "VERSION"), "opt/VERSION"),
        };

        // systemd unit, CLI wrapper and Collabora config only exist on Linux. The unit matters most: it
        // carries operator-added environment entries that exist nowhere else.
        if (OperatingSystem.IsLinux())
        {
            candidates.Add((Path.Combine("/etc/systemd/system", "dotnetcloud.service"), "system/systemd/dotnetcloud.service"));
            candidates.Add((Path.Combine("/usr/local/bin", "dotnetcloud"), "system/bin/dotnetcloud"));
            candidates.Add((Path.Combine(coolwsdDirectory, "coolwsd.xml"), "system/coolwsd/coolwsd.xml"));
            candidates.Add((Path.Combine(coolwsdDirectory, "cert.pem"), "system/coolwsd/cert.pem"));
            candidates.Add((Path.Combine(coolwsdDirectory, "ca-chain.cert.pem"), "system/coolwsd/ca-chain.cert.pem"));
        }

        var certsDirectory = Path.Combine(configDirectory, "certs");
        if (Directory.Exists(certsDirectory))
        {
            foreach (var file in Directory.EnumerateFiles(certsDirectory, "*", SearchOption.TopDirectoryOnly))
                candidates.Add((file, "config/certs/" + Path.GetFileName(file)));
        }

        var entries = new List<(string Source, string EntryName)>();
        var warnings = new List<string>();

        foreach (var candidate in candidates)
        {
            if (!File.Exists(candidate.Source))
                continue;

            if (!CanRead(candidate.Source))
            {
                // Collabora's config is root:cool 640 on a system install; the hardened service
                // account cannot read it. The CLI backup (run as root) captures it instead.
                warnings.Add($"Not readable by the service account: {candidate.Source}");
                continue;
            }

            entries.Add(candidate);
        }

        return (entries, warnings);
    }

    /// <summary>Returns <see langword="true"/> when the file can be opened for reading.</summary>
    private static bool CanRead(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void CopyDirectory(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);

        foreach (var directory in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sourceDir, directory);
            Directory.CreateDirectory(Path.Combine(targetDir, relative));
        }

        foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(sourceDir, file);
            var targetFile = Path.Combine(targetDir, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
            File.Copy(file, targetFile, overwrite: true);
        }
    }
}
