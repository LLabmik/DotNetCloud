using System.Diagnostics;
using System.Globalization;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace DotNetCloud.Core.Server.Services;

/// <summary>
/// Background service that reads backup configuration from system settings and
/// executes scheduled backups at the configured time interval.
/// </summary>
public sealed class BackupHostedService : BackgroundService
{
    private static readonly TimeSpan PollingInterval = TimeSpan.FromMinutes(5);
    private const string Module = "dotnetcloud.core";
    private const string ServiceName = "Backup Hosted Service";

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IBackgroundServiceTracker _tracker;
    private readonly IAdminEmailDispatcher? _adminEmailDispatcher;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<BackupHostedService> _logger;

    // "Last successful scheduled backup" is persisted in system settings, not held in memory:
    // a restart after the scheduled time otherwise ran a full backup on every deploy or crash,
    // and a failure was never retried because the in-memory date had already advanced.
    private const string LastScheduledRunSetting = "Backup:LastScheduledRunUtc";

    /// <summary>
    /// Initializes a new instance of the <see cref="BackupHostedService"/> class.
    /// </summary>
    public BackupHostedService(
        IServiceScopeFactory scopeFactory,
        IBackgroundServiceTracker tracker,
        ILogger<BackupHostedService> logger,
        IAdminEmailDispatcher? adminEmailDispatcher = null,
        TimeProvider? timeProvider = null)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _adminEmailDispatcher = adminEmailDispatcher;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("BackupHostedService started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CheckAndRunScheduledBackupAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in BackupHostedService polling loop.");
            }

            try
            {
                await Task.Delay(PollingInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        _logger.LogInformation("BackupHostedService stopped.");
    }

    private async Task CheckAndRunScheduledBackupAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var settingsService = scope.ServiceProvider.GetRequiredService<IAdminSettingsService>();
        var backupService = scope.ServiceProvider.GetRequiredService<IBackupService>();

        // Read backup settings
        var settings = await settingsService.ListSettingsAsync(Module);

        var enabled = GetBoolSetting(settings, "Backup:Enabled");
        if (!enabled)
            return;

        var scheduleStr = GetStringSetting(settings, "Backup:Schedule", "daily");
        var timeStr = GetStringSetting(settings, "Backup:TimeUtc", "02:00");
        var dayOfWeekStr = GetStringSetting(settings, "Backup:DayOfWeek", "Sunday");

        // Parse the scheduled time
        if (!TimeOnly.TryParse(timeStr, out var scheduledTime))
            scheduledTime = new TimeOnly(2, 0); // default 02:00 UTC

        var now = DateTime.UtcNow;
        var todayScheduled = now.Date.Add(scheduledTime.ToTimeSpan());

        var lastRunRaw = GetStringSetting(settings, LastScheduledRunSetting);
        var lastRunDate = DateTime.TryParse(
            lastRunRaw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
            out var parsedLastRun)
            ? parsedLastRun.Date
            : (DateTime?)null;

        // Determine if we should run now
        var shouldRun = scheduleStr.ToLowerInvariant() switch
        {
            "daily" => now >= todayScheduled && lastRunDate != now.Date,
            "weekly" => now.DayOfWeek.ToString().Equals(dayOfWeekStr, StringComparison.OrdinalIgnoreCase)
                        && now >= todayScheduled
                        && lastRunDate != now.Date,
            "manual" => false,
            _ => false,
        };

        if (!shouldRun)
            return;

        _logger.LogInformation("Starting scheduled backup (schedule: {Schedule}, time: {Time} UTC).",
            scheduleStr, timeStr);

        var sw = Stopwatch.StartNew();
        var options = BuildBackupOptionsFromSettings(settings);

        _tracker.RecordRunStarting(ServiceName);

        try
        {
            var result = await backupService.CreateBackupAsync(null, options, cancellationToken);

            sw.Stop();

            if (result.Success)
            {
                // Only a completed backup advances the schedule; a failed attempt is retried on
                // the next poll instead of waiting a day.
                await settingsService.UpsertSettingAsync(Module, LastScheduledRunSetting, new UpsertSystemSettingDto
                {
                    Value = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                    Description = "Last successful scheduled backup (UTC).",
                });

                _tracker.RecordRun(ServiceName, DateTimeOffset.UtcNow, sw.Elapsed, true,
                    $"Backup completed: {result.FilePath} ({result.FileCount} files, {result.SizeBytes:N0} bytes)");

                _logger.LogInformation("Scheduled backup completed: {Path} ({Count} files, {Size:N0} bytes, {Duration}s)",
                    result.FilePath, result.FileCount, result.SizeBytes, sw.Elapsed.TotalSeconds);

                if (GetBoolSetting(settings, "Backup:NotifyOnSuccess"))
                {
                    _logger.LogInformation("Backup notification: success - {Path} ({Count} files, {Size})",
                        result.FilePath, result.FileCount, FormatSize(result.SizeBytes));

                    await NotifyAdminEmailAsync(new AdminEmailEvent
                    {
                        EventKey = AdminEmailEventKeys.BackupSucceeded,
                        Group = AdminEmailGroup.System,
                        Title = "Scheduled backup succeeded",
                        Summary = $"The scheduled backup completed with {result.FileCount} file(s) ({FormatSize(result.SizeBytes)}).",
                        DetailRows =
                        [
                            new AdminEmailDetailRow("File", result.FilePath ?? string.Empty),
                            new AdminEmailDetailRow("Files", result.FileCount.ToString(CultureInfo.InvariantCulture)),
                            new AdminEmailDetailRow("Size", FormatSize(result.SizeBytes)),
                            new AdminEmailDetailRow("Duration", $"{sw.Elapsed.TotalSeconds:F1} s"),
                        ],
                        ActionUrl = "/admin/backup",
                        OccurredAtUtc = _timeProvider.GetUtcNow().UtcDateTime,
                    });
                }
            }
            else
            {
                _tracker.RecordRun(ServiceName, DateTimeOffset.UtcNow, sw.Elapsed, false, result.ErrorMessage);
                _logger.LogError("Scheduled backup failed: {Error}", result.ErrorMessage);

                if (GetBoolSetting(settings, "Backup:NotifyOnFailure", defaultValue: true))
                {
                    _logger.LogWarning("Backup notification: failure - {Error}", result.ErrorMessage);

                    await NotifyAdminEmailAsync(new AdminEmailEvent
                    {
                        EventKey = AdminEmailEventKeys.BackupFailed,
                        Group = AdminEmailGroup.System,
                        Title = "Scheduled backup failed",
                        Summary = Truncate(result.ErrorMessage) ?? "The scheduled backup reported a failure.",
                        DetailRows = [new AdminEmailDetailRow("Schedule", scheduleStr)],
                        ActionUrl = "/admin/backup",
                        OccurredAtUtc = _timeProvider.GetUtcNow().UtcDateTime,
                    });
                }
            }
        }
        catch (Exception ex)
        {
            sw.Stop();
            _tracker.RecordRun(ServiceName, DateTimeOffset.UtcNow, sw.Elapsed, false, ex.Message);
            _logger.LogError(ex, "Scheduled backup threw an exception.");

            if (GetBoolSetting(settings, "Backup:NotifyOnFailure", defaultValue: true))
            {
                await NotifyAdminEmailAsync(new AdminEmailEvent
                {
                    EventKey = AdminEmailEventKeys.BackupFailed,
                    Group = AdminEmailGroup.System,
                    Title = "Scheduled backup failed",
                    Summary = Truncate(ex.Message) ?? "The scheduled backup threw an exception.",
                    DetailRows =
                    [
                        new AdminEmailDetailRow("Exception", ex.GetType().Name),
                        new AdminEmailDetailRow("Schedule", scheduleStr),
                    ],
                    ActionUrl = "/admin/backup",
                    OccurredAtUtc = _timeProvider.GetUtcNow().UtcDateTime,
                });
            }
        }
    }

    private static BackupOptions BuildBackupOptionsFromSettings(IReadOnlyList<SystemSettingDto> settings)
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

    private static string GetStringSetting(IReadOnlyList<SystemSettingDto> settings, string key, string defaultValue = "")
    {
        return settings.FirstOrDefault(s => s.Key == key)?.Value ?? defaultValue;
    }

    private static bool GetBoolSetting(IReadOnlyList<SystemSettingDto> settings, string key, bool defaultValue = false)
    {
        var val = GetStringSetting(settings, key);
        return string.IsNullOrEmpty(val) ? defaultValue : bool.TryParse(val, out var b) ? b : defaultValue;
    }

    private Task NotifyAdminEmailAsync(AdminEmailEvent adminEvent)
    {
        if (_adminEmailDispatcher is null)
        {
            return Task.CompletedTask;
        }

        try
        {
            return _adminEmailDispatcher.EnqueueAsync(adminEvent);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to enqueue the backup administrator email.");
            return Task.CompletedTask;
        }
    }

    private static string? Truncate(string? value, int maxLength = 300)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
        < 1024 * 1024 * 1024 => $"{bytes / (1024.0 * 1024.0):F1} MB",
        _ => $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB",
    };

}
