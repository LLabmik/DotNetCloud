using System.Globalization;
using DotNetCloud.Core.Auth.Configuration;
using DotNetCloud.Core.Constants;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Settings;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DotNetCloud.Core.Auth.Services;

/// <summary>
/// Reads, validates and saves the administrator email notification settings
/// (<c>AdminEmail:*</c> system settings in the <c>dotnetcloud.core</c> module).
/// </summary>
/// <remarks>
/// <para>
/// Registered as a singleton: the settings are cached for 30 seconds in <see cref="IMemoryCache"/>
/// and the last good snapshot plus the in-memory test/send status live for the process lifetime.
/// </para>
/// <para>
/// <c>AdminEmail:Password</c> is stored encrypted with <see cref="IModuleSettingCipher"/> under
/// the <c>dotnetcloud.core</c> scope. If the cipher is unavailable or decryption fails the
/// password is treated as unset (fail-closed, no plaintext fallback).
/// </para>
/// </remarks>
public sealed class AdminEmailSettingsProvider : IAdminEmailSettingsProvider, IAdminEmailRuntimeSettingsProvider
{
    internal const string CacheKey = "dotnetcloud.core.AdminEmailSettings.v1";

    /// <summary>How long a loaded settings snapshot is cached before the database is read again.</summary>
    internal static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(30);

    private const string KeyPrefix = "AdminEmail:";

    private readonly IDbContextFactory _dbContextFactory;
    private readonly IModuleSettingCipher? _cipher;
    private readonly IOptions<SmtpOptions> _smtpOptions;
    private readonly IMemoryCache _cache;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AdminEmailSettingsProvider> _logger;
    private readonly IAdminEmailRelayCounter? _relayCounter;

    private readonly object _gate = new();
    private AdminEmailRuntimeSettings? _lastRuntime;
    private AdminEmailSettingsDto? _lastKnown;
    private AdminEmailTestResultDto? _lastTest;
    private AdminEmailSendErrorDto? _lastSendError;

    /// <summary>Initializes a new instance of <see cref="AdminEmailSettingsProvider"/>.</summary>
    /// <param name="dbContextFactory">Factory used to create a short-lived context per read/write.</param>
    /// <param name="cipher">Protects the stored SMTP password; when absent the password is treated as unset.</param>
    /// <param name="smtpOptions">Legacy <c>Smtp</c> configuration section, used as the BaseUrl fallback.</param>
    /// <param name="cache">Cache for the loaded settings.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="relayCounter">Rolling 24-hour relay usage shown on the settings page.</param>
    public AdminEmailSettingsProvider(
        IDbContextFactory dbContextFactory,
        IModuleSettingCipher? cipher,
        IOptions<SmtpOptions> smtpOptions,
        IMemoryCache cache,
        TimeProvider timeProvider,
        ILogger<AdminEmailSettingsProvider> logger,
        IAdminEmailRelayCounter? relayCounter = null)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _cipher = cipher;
        _smtpOptions = smtpOptions ?? throw new ArgumentNullException(nameof(smtpOptions));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _relayCounter = relayCounter;
    }

    /// <inheritdoc />
    public AdminEmailSettingsDto? LastKnown
    {
        get
        {
            lock (_gate)
            {
                return _lastKnown;
            }
        }
    }

    /// <inheritdoc />
    public AdminEmailTestResultDto? LastTest
    {
        get
        {
            lock (_gate)
            {
                return _lastTest;
            }
        }
    }

    /// <inheritdoc />
    public AdminEmailSendErrorDto? LastSendError
    {
        get
        {
            lock (_gate)
            {
                return _lastSendError;
            }
        }
    }

    /// <inheritdoc />
    public async Task<AdminEmailSettingsDto> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        var runtime = await GetRuntimeAsync(cancellationToken);
        var dto = ToDto(runtime);

        if (_relayCounter is not null)
        {
            try
            {
                var usage = await _relayCounter.GetUsageAsync(runtime.DailyRelayLimit, cancellationToken);
                dto.RelaysUsedLast24Hours = usage.UsedLast24Hours;
                dto.NextRelayFreeAtUtc = usage.NextFreeAt?.UtcDateTime;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "The administrator email relay usage could not be read for the settings page.");
            }
        }

        return dto;
    }

    /// <inheritdoc />
    public async Task<AdminEmailRuntimeSettings> GetRuntimeAsync(CancellationToken cancellationToken = default)
    {
        if (_cache.TryGetValue(CacheKey, out AdminEmailRuntimeSettings? cached) && cached is not null)
        {
            return cached;
        }

        try
        {
            var runtime = await LoadAsync(cancellationToken);
            _cache.Set(CacheKey, runtime, CacheDuration);
            lock (_gate)
            {
                _lastRuntime = runtime;
                _lastKnown = ToDto(runtime);
            }

            return runtime;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A database outage must not silence the "database unavailable" mail or break the
            // dispatcher loop: reuse the last good snapshot, or report the feature as disabled.
            _logger.LogWarning(ex, "Administrator email settings could not be read from the database; using the last known snapshot.");
            AdminEmailRuntimeSettings? snapshot;
            lock (_gate)
            {
                snapshot = _lastRuntime;
            }

            return snapshot ?? CreateDisabledRuntime();
        }
    }

    /// <inheritdoc />
    public async Task<string> GetEffectiveBaseUrlAsync(CancellationToken cancellationToken = default)
    {
        var runtime = await GetRuntimeAsync(cancellationToken);
        return runtime.EffectiveBaseUrl;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> SaveAsync(AdminEmailSettingsUpdateDto dto, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dto);

        var error = AdminEmailSettingsValidator.Validate(dto);
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(dto));
        }

        var security = AdminEmailSettingsValidator.NormalizeSecurity(dto.Security)
            ?? SystemSettingKeys.AdminEmailSecurityDefault;
        var fromName = string.IsNullOrWhiteSpace(dto.FromName)
            ? SystemSettingKeys.AdminEmailFromNameDefault
            : dto.FromName!.Trim();

        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [SystemSettingKeys.AdminEmailEnabled] = dto.Enabled ? "true" : "false",
            [SystemSettingKeys.AdminEmailHost] = (dto.Host ?? string.Empty).Trim(),
            [SystemSettingKeys.AdminEmailPort] = dto.Port.ToString(CultureInfo.InvariantCulture),
            [SystemSettingKeys.AdminEmailSecurity] = security,
            [SystemSettingKeys.AdminEmailUsername] = (dto.Username ?? string.Empty).Trim(),
            [SystemSettingKeys.AdminEmailFromAddress] = (dto.FromAddress ?? string.Empty).Trim(),
            [SystemSettingKeys.AdminEmailFromName] = fromName,
            [SystemSettingKeys.AdminEmailBaseUrl] = (dto.BaseUrl ?? string.Empty).Trim(),
            [SystemSettingKeys.AdminEmailNotifySecurity] = dto.NotifySecurity ? "true" : "false",
            [SystemSettingKeys.AdminEmailNotifyUsers] = dto.NotifyUsers ? "true" : "false",
            [SystemSettingKeys.AdminEmailNotifyModules] = dto.NotifyModules ? "true" : "false",
            [SystemSettingKeys.AdminEmailNotifySystem] = dto.NotifySystem ? "true" : "false",
            [SystemSettingKeys.AdminEmailExtraRecipients] =
                AdminEmailSettingsValidator.NormalizeExtraRecipients(dto.ExtraRecipients),
            [SystemSettingKeys.AdminEmailDailyRelayLimit] = dto.DailyRelayLimit.ToString(CultureInfo.InvariantCulture),
        };

        if (dto.ClearPassword && string.IsNullOrEmpty(dto.Password))
        {
            values[SystemSettingKeys.AdminEmailPassword] = string.Empty;
        }
        else if (!string.IsNullOrEmpty(dto.Password))
        {
            if (_cipher is null)
            {
                throw new InvalidOperationException(
                    "Settings protection is unavailable, so the SMTP password cannot be stored.");
            }

            values[SystemSettingKeys.AdminEmailPassword] = _cipher.Protect(
                SystemSettingKeys.CoreModule, dto.Password);
        }

        await using var dbContext = _dbContextFactory.CreateDbContext();

        var existing = await dbContext.SystemSettings
            .AsTracking()
            .Where(s => s.Module == SystemSettingKeys.CoreModule && s.Key.StartsWith(KeyPrefix))
            .ToListAsync(cancellationToken);

        var changed = new List<string>();
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        foreach (var (key, value) in values)
        {
            var row = existing.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.Ordinal));
            if (row is null)
            {
                dbContext.SystemSettings.Add(new SystemSetting
                {
                    Module = SystemSettingKeys.CoreModule,
                    Key = key,
                    Value = value,
                    Description = string.Empty,
                    UpdatedAt = now,
                });
                changed.Add(key);
            }
            else if (!string.Equals(row.Value, value, StringComparison.Ordinal))
            {
                row.Value = value;
                row.UpdatedAt = now;
                changed.Add(key);
            }
        }

        if (changed.Count > 0)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            _logger.LogInformation(
                "Administrator email settings updated ({Count} key(s) changed by an administrator).",
                changed.Count);
        }

        Invalidate();
        return changed;
    }

    /// <inheritdoc />
    public void Invalidate() => _cache.Remove(CacheKey);

    /// <inheritdoc />
    public void RecordTestResult(AdminEmailTestResultDto result)
    {
        ArgumentNullException.ThrowIfNull(result);
        lock (_gate)
        {
            _lastTest = result;
        }
    }

    /// <inheritdoc />
    public void RecordSendError(string eventKey, string errorType)
    {
        lock (_gate)
        {
            _lastSendError = new AdminEmailSendErrorDto
            {
                AtUtc = _timeProvider.GetUtcNow().UtcDateTime,
                EventKey = eventKey,
                ErrorType = errorType,
            };
        }
    }

    private async Task<AdminEmailRuntimeSettings> LoadAsync(CancellationToken cancellationToken)
    {
        await using var dbContext = _dbContextFactory.CreateDbContext();

        var rows = await dbContext.SystemSettings
            .AsNoTracking()
            .Where(s => s.Module == SystemSettingKeys.CoreModule && s.Key.StartsWith(KeyPrefix))
            .ToDictionaryAsync(s => s.Key, s => s.Value, cancellationToken);

        return Build(rows);
    }

    private AdminEmailRuntimeSettings Build(IReadOnlyDictionary<string, string> rows)
    {
        string Get(string key, string fallback) =>
            rows.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : fallback;

        var host = Get(SystemSettingKeys.AdminEmailHost, SystemSettingKeys.AdminEmailHostDefault).Trim();
        var port = int.TryParse(
            Get(SystemSettingKeys.AdminEmailPort, SystemSettingKeys.AdminEmailPortDefault),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var parsedPort)
            && parsedPort >= SystemSettingKeys.AdminEmailPortMin
            && parsedPort <= SystemSettingKeys.AdminEmailPortMax
            ? parsedPort
            : int.Parse(SystemSettingKeys.AdminEmailPortDefault, CultureInfo.InvariantCulture);
        var security = AdminEmailSettingsValidator.NormalizeSecurity(
            Get(SystemSettingKeys.AdminEmailSecurity, SystemSettingKeys.AdminEmailSecurityDefault))
            ?? SystemSettingKeys.AdminEmailSecurityDefault;
        var username = Get(SystemSettingKeys.AdminEmailUsername, SystemSettingKeys.AdminEmailUsernameDefault).Trim();
        if (string.Equals(security, SystemSettingKeys.AdminEmailSecurityNone, StringComparison.Ordinal)
            && username.Length > 0)
        {
            // The generic settings API can write raw AdminEmail:* rows without validation: never
            // let stored credentials be sent over an unencrypted connection. Fail closed to the
            // default secure mode.
            security = SystemSettingKeys.AdminEmailSecurityDefault;
        }

        var password = DecryptPassword(rows.TryGetValue(SystemSettingKeys.AdminEmailPassword, out var cipherText)
            ? cipherText
            : string.Empty);
        var fromAddress = Get(SystemSettingKeys.AdminEmailFromAddress, SystemSettingKeys.AdminEmailFromAddressDefault).Trim();
        var fromName = Get(SystemSettingKeys.AdminEmailFromName, SystemSettingKeys.AdminEmailFromNameDefault);
        var baseUrl = Get(SystemSettingKeys.AdminEmailBaseUrl, SystemSettingKeys.AdminEmailBaseUrlDefault).Trim();
        var extraRecipients = AdminEmailSettingsValidator
            .SplitExtraRecipients(rows.TryGetValue(SystemSettingKeys.AdminEmailExtraRecipients, out var extraRaw) ? extraRaw : string.Empty)
            .Where(AdminEmailSettingsValidator.IsValidEmail)
            .ToList();
        var dailyRelayLimit = int.TryParse(
            Get(SystemSettingKeys.AdminEmailDailyRelayLimit, SystemSettingKeys.AdminEmailDailyRelayLimitDefault),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var parsedRelayLimit)
            && parsedRelayLimit >= SystemSettingKeys.AdminEmailDailyRelayLimitMin
            && parsedRelayLimit <= SystemSettingKeys.AdminEmailDailyRelayLimitMax
            ? parsedRelayLimit
            : int.Parse(SystemSettingKeys.AdminEmailDailyRelayLimitDefault, CultureInfo.InvariantCulture);

        var isConfigured = host.Length > 0
            && fromAddress.Length > 0
            && AdminEmailSettingsValidator.IsValidEmail(fromAddress)
            && (username.Length == 0 || password.Length > 0);

        return new AdminEmailRuntimeSettings
        {
            Enabled = GetBool(rows, SystemSettingKeys.AdminEmailEnabled, defaultValue: false),
            Host = host,
            Port = port,
            Security = security,
            Username = username,
            Password = password,
            HasPassword = password.Length > 0,
            FromAddress = fromAddress,
            FromName = fromName,
            BaseUrl = baseUrl,
            EffectiveBaseUrl = baseUrl.Length > 0
                ? baseUrl
                : (_smtpOptions.Value.BaseUrl ?? string.Empty),
            NotifySecurity = GetBool(rows, SystemSettingKeys.AdminEmailNotifySecurity, defaultValue: true),
            NotifyUsers = GetBool(rows, SystemSettingKeys.AdminEmailNotifyUsers, defaultValue: true),
            NotifyModules = GetBool(rows, SystemSettingKeys.AdminEmailNotifyModules, defaultValue: true),
            NotifySystem = GetBool(rows, SystemSettingKeys.AdminEmailNotifySystem, defaultValue: true),
            ExtraRecipients = extraRecipients,
            DailyRelayLimit = dailyRelayLimit,
            IsConfigured = isConfigured,
        };
    }

    private string DecryptPassword(string storedValue)
    {
        if (string.IsNullOrEmpty(storedValue))
        {
            return string.Empty;
        }

        if (_cipher is null)
        {
            _logger.LogWarning(
                "Administrator email settings protection is unavailable; the stored SMTP password is treated as unset.");
            return string.Empty;
        }

        try
        {
            return _cipher.Unprotect(SystemSettingKeys.CoreModule, storedValue);
        }
        catch (Exception ex)
        {
            // Fail closed: no plaintext fallback, and the stored value is never logged.
            _logger.LogWarning(
                ex,
                "The stored administrator email SMTP password could not be decrypted ({ErrorType}); treating it as unset.",
                ex.GetType().Name);
            return string.Empty;
        }
    }

    private AdminEmailSettingsDto ToDto(AdminEmailRuntimeSettings runtime) => new()
    {
        Enabled = runtime.Enabled,
        Host = runtime.Host,
        Port = runtime.Port,
        Security = runtime.Security,
        Username = runtime.Username,
        HasPassword = runtime.HasPassword,
        FromAddress = runtime.FromAddress,
        FromName = runtime.FromName,
        BaseUrl = runtime.BaseUrl,
        NotifySecurity = runtime.NotifySecurity,
        NotifyUsers = runtime.NotifyUsers,
        NotifyModules = runtime.NotifyModules,
        NotifySystem = runtime.NotifySystem,
        ExtraRecipients = string.Join(", ", runtime.ExtraRecipients),
        DailyRelayLimit = runtime.DailyRelayLimit,
        IsConfigured = runtime.IsConfigured,
        LastTest = LastTest,
        LastSendError = LastSendError,
    };

    private AdminEmailRuntimeSettings CreateDisabledRuntime() => new()
    {
        EffectiveBaseUrl = _smtpOptions.Value.BaseUrl ?? string.Empty,
    };

    private static bool GetBool(IReadOnlyDictionary<string, string> rows, string key, bool defaultValue)
    {
        if (!rows.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return defaultValue;
        }

        return bool.TryParse(raw, out var parsed) ? parsed : defaultValue;
    }
}
