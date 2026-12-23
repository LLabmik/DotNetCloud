using System.Text.Json;
using DotNetCloud.Core.Data.Naming;

namespace DotNetCloud.CLI.Infrastructure;

/// <summary>
/// Manages CLI configuration file loading and persistence.
/// Configuration is resolved in priority order:
/// 1. DOTNETCLOUD_CONFIG_DIR environment variable (set by systemd unit)
/// 2. /etc/dotnetcloud (system install on Linux)
/// 3. Platform-specific user config (~/.config/dotnetcloud on Linux, %APPDATA%\dotnetcloud on Windows)
/// </summary>
internal static class CliConfiguration
{
    internal const int CurrentConfigSchemaVersion = 2;

    private const string ConfigFileName = "config.json";
    private const string SystemConfigDir = "/etc/dotnetcloud";

    private static readonly string ConfigDirectory = ResolveConfigDirectory();
    private static readonly string ConfigFilePath = Path.Combine(ConfigDirectory, ConfigFileName);

    /// <summary>
    /// Whether the resolved config directory is the system install path (/etc/dotnetcloud).
    /// Used to set FHS-compliant defaults for data/log/backup directories.
    /// </summary>
    internal static bool IsSystemInstall => ConfigDirectory == SystemConfigDir;

    private static string ResolveConfigDirectory()
    {
        // 1. Explicit env var (set by systemd unit, Docker, etc.)
        var envDir = Environment.GetEnvironmentVariable("DOTNETCLOUD_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            return envDir;
        }

        // 2. System install path on Linux (created by install.sh)
        if (!OperatingSystem.IsWindows() && Directory.Exists(SystemConfigDir))
        {
            return SystemConfigDir;
        }

        // 3. User-local config (dev/Windows)
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "dotnetcloud");
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>
    /// Loads the CLI configuration from disk.
    /// Returns a default configuration if the file does not exist.
    /// </summary>
    public static CliConfig Load()
    {
        if (!File.Exists(ConfigFilePath))
        {
            return new CliConfig();
        }

        var json = File.ReadAllText(ConfigFilePath);
        var config = JsonSerializer.Deserialize<CliConfig>(json, JsonOptions) ?? new CliConfig();
        NormalizeProviderFields(config);
        return config;
    }

    /// <summary>
    /// Attempts to load the CLI configuration without throwing.
    /// </summary>
    /// <param name="config">Loaded configuration when successful; otherwise a default instance.</param>
    /// <param name="errorMessage">A user-facing error message when loading fails.</param>
    /// <returns><c>true</c> when the config file was read and parsed successfully; otherwise <c>false</c>.</returns>
    public static bool TryLoad(out CliConfig config, out string? errorMessage)
    {
        config = new CliConfig();
        errorMessage = null;

        if (!File.Exists(ConfigFilePath))
        {
            errorMessage = $"Configuration file not found: {ConfigFilePath}";
            return false;
        }

        try
        {
            var json = File.ReadAllText(ConfigFilePath);
            config = JsonSerializer.Deserialize<CliConfig>(json, JsonOptions) ?? new CliConfig();
            NormalizeProviderFields(config);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            errorMessage = $"Permission denied reading '{ConfigFilePath}'. " +
                "Run with sudo or add your user to the 'dotnetcloud' group.";
            return false;
        }
        catch (IOException ex)
        {
            errorMessage = $"Could not read configuration file '{ConfigFilePath}': {ex.Message}";
            return false;
        }
        catch (JsonException ex)
        {
            errorMessage = $"Configuration file '{ConfigFilePath}' is invalid JSON: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Saves the CLI configuration to disk.
    /// </summary>
    public static void Save(CliConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        NormalizeProviderFields(config);

        Directory.CreateDirectory(ConfigDirectory);
        var json = JsonSerializer.Serialize(config, JsonOptions);
        File.WriteAllText(ConfigFilePath, json);
    }

    internal static bool TryResolveDatabaseProvider(string? configuredProvider, out DatabaseProvider provider)
    {
        return DatabaseProviderConfiguration.TryParseConfiguredProvider(configuredProvider, out provider);
    }

    private static void NormalizeProviderFields(CliConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var canonicalCandidate = !string.IsNullOrWhiteSpace(config.Database.Provider)
            ? config.Database.Provider
            : config.DatabaseProvider;

        if (DatabaseProviderConfiguration.TryParseConfiguredProvider(canonicalCandidate, out var provider))
        {
            var canonicalValue = DatabaseProviderConfiguration.ToConfigValue(provider);
            config.DatabaseProvider = canonicalValue;
            config.Database.Provider = canonicalValue;
            return;
        }

        if (string.IsNullOrWhiteSpace(config.Database.Provider) && !string.IsNullOrWhiteSpace(config.DatabaseProvider))
        {
            config.Database.Provider = config.DatabaseProvider;
        }
        else if (string.IsNullOrWhiteSpace(config.DatabaseProvider) && !string.IsNullOrWhiteSpace(config.Database.Provider))
        {
            config.DatabaseProvider = config.Database.Provider;
        }
    }

    /// <summary>
    /// Returns the path to the configuration file.
    /// </summary>
    public static string GetConfigFilePath() => ConfigFilePath;

    /// <summary>
    /// Returns the resolved configuration directory path.
    /// </summary>
    public static string GetConfigDirectory() => ConfigDirectory;

    /// <summary>
    /// Checks whether a configuration file exists.
    /// </summary>
    public static bool ConfigExists() => File.Exists(ConfigFilePath);
}

/// <summary>
/// Represents the persisted CLI configuration (database, server, modules).
/// </summary>
internal sealed class CliConfig
{
    /// <summary>
    /// Schema version for config compatibility and upgrade migrations.
    /// </summary>
    public int ConfigSchemaVersion { get; set; } = CliConfiguration.CurrentConfigSchemaVersion;

    /// <summary>
    /// The database provider name (PostgreSQL, SqlServer).
    /// </summary>
    public string DatabaseProvider { get; set; } = string.Empty;

    /// <summary>
    /// Canonical database section (supports Database:Provider key mapping).
    /// </summary>
    public CliDatabaseConfig Database { get; set; } = new();

    /// <summary>
    /// The database connection string.
    /// </summary>
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>
    /// The server HTTP port.
    /// </summary>
    public int HttpPort { get; set; } = 5080;

    /// <summary>
    /// The server HTTPS port.
    /// </summary>
    public int HttpsPort { get; set; } = 5443;

    /// <summary>
    /// Whether HTTPS is enabled.
    /// </summary>
    public bool EnableHttps { get; set; } = true;

    /// <summary>
    /// The path to the TLS certificate file (PFX or PEM).
    /// </summary>
    public string? TlsCertificatePath { get; set; }

    /// <summary>
    /// Whether Let's Encrypt automatic certificate provisioning is enabled.
    /// </summary>
    public bool UseLetsEncrypt { get; set; }

    /// <summary>
    /// Whether a private self-signed TLS certificate should be generated and used.
    /// </summary>
    public bool UseSelfSignedTls { get; set; }

    /// <summary>
    /// The domain name for Let's Encrypt (e.g., "cloud.example.com").
    /// </summary>
    public string? LetsEncryptDomain { get; set; }

    /// <summary>
    /// Hostname or IP used as the primary subject/SAN when generating a self-signed TLS certificate.
    /// </summary>
    public string? SelfSignedTlsHost { get; set; }

    /// <summary>
    /// Reverse-proxy trust configuration (trusted upstream IPs whose forwarded headers are honored).
    /// </summary>
    public CliReverseProxyConfig ReverseProxy { get; set; } = new();

    /// <summary>
    /// The organization name created during setup.
    /// </summary>
    public string? OrganizationName { get; set; }

    /// <summary>
    /// The admin user email created during setup.
    /// </summary>
    public string? AdminEmail { get; set; }

    /// <summary>
    /// The admin username created during setup (used for login).
    /// </summary>
    public string? AdminUsername { get; set; }

    /// <summary>
    /// Whether TOTP MFA should be enabled for the admin user on first login.
    /// Set during interactive setup when the user answers Yes to the MFA prompt.
    /// </summary>
    public bool EnableAdminMfa { get; set; }

    /// <summary>
    /// List of module IDs selected during setup.
    /// </summary>
    public List<string> EnabledModules { get; set; } = [];

    /// <summary>
    /// The path to the data directory for file storage.
    /// Defaults to FHS path on system installs, user-local path otherwise.
    /// </summary>
    public string DataDirectory { get; set; } = CliConfiguration.IsSystemInstall
        ? "/var/lib/dotnetcloud"
        : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "dotnetcloud", "data");

    /// <summary>
    /// The path to the log directory.
    /// Defaults to FHS path on system installs, user-local path otherwise.
    /// </summary>
    public string LogDirectory { get; set; } = CliConfiguration.IsSystemInstall
        ? "/var/log/dotnetcloud"
        : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "dotnetcloud", "logs");

    /// <summary>
    /// The backup output directory.
    /// Defaults to FHS path on system installs, user-local path otherwise.
    /// </summary>
    public string BackupDirectory { get; set; } = CliConfiguration.IsSystemInstall
        ? "/var/lib/dotnetcloud/backups"
        : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "dotnetcloud", "backups");

    /// <summary>
    /// How Collabora Online is configured: None, BuiltIn, or External.
    /// </summary>
    public string CollaboraMode { get; set; } = "None";

    /// <summary>
    /// URL of an externally-managed Collabora Online server.
    /// Used when <see cref="CollaboraMode"/> is "External".
    /// </summary>
    public string CollaboraUrl { get; set; } = string.Empty;

    /// <summary>
    /// HMAC-SHA256 signing key for WOPI access tokens (≥ 32 characters).
    /// Auto-generated on first server start if empty.
    /// </summary>
    public string WopiTokenSigningKey { get; set; } = string.Empty;

    /// <summary>
    /// Directory where the built-in Collabora CODE is installed.
    /// Used when <see cref="CollaboraMode"/> is "BuiltIn".
    /// On system installs Collabora is managed via APT, so this is not used.
    /// </summary>
    public string CollaboraDirectory { get; set; } = CliConfiguration.IsSystemInstall
        ? "/usr/share/coolwsd"
        : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "dotnetcloud", "collabora");

    /// <summary>
    /// When the setup wizard was last run.
    /// </summary>
    public DateTime? SetupCompletedAt { get; set; }

    /// <summary>
    /// Keys this CLI version does not model. They are preserved across <c>setup</c>, certificate
    /// renewal and every other command that re-saves the file, so operator-managed sections such as
    /// <c>Files:DefaultUserContent:RootPath</c> are never dropped.
    /// </summary>
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? AdditionalSettings { get; set; }
}

/// <summary>
/// Canonical database configuration section.
/// </summary>
internal sealed class CliDatabaseConfig
{
    /// <summary>
    /// The configured database provider.
    /// </summary>
    public string Provider { get; set; } = string.Empty;
}

/// <summary>
/// Reverse-proxy trust configuration persisted in <c>config.json</c> and consumed by
/// the server's forwarded-headers middleware (<c>ReverseProxy:KnownProxies</c>).
/// </summary>
internal sealed class CliReverseProxyConfig
{
    /// <summary>
    /// IP addresses of reverse proxies allowed to supply forwarded headers.
    /// </summary>
    public List<string> KnownProxies { get; set; } = [];
}
