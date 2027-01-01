using System.CommandLine;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DotNetCloud.CLI.Infrastructure;
using DotNetCloud.Core.Constants;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Settings;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Modules;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DotNetCloud.CLI.Commands;

/// <summary>
/// Interactive first-run wizard: database selection, connection string,
/// admin user creation, organization setup, TLS configuration, and module selection.
/// </summary>
internal static class SetupCommand
{
    private const int TotalSteps = 9;
    private const string DefaultPostgreSqlDatabase = "dotnetcloud";
    private const string DefaultPostgreSqlUser = "dotnetcloud";
    private const string ReverseProxyBeginnerGuideUrl = "https://github.com/LLabmik/DotNetCloud/blob/main/docs/admin/server/REVERSE_PROXY_BEGINNER_GUIDE.md";

    /// <summary>
    /// Optional modules offered during setup. Required modules (see
    /// <see cref="DotNetCloud.Core.Modules.RequiredModules"/>) are always
    /// enabled and are intentionally excluded here.
    /// </summary>
    internal static readonly string[] OptionalModules = new[]
    {
        "dotnetcloud.tracks",
        "dotnetcloud.music",
        "dotnetcloud.photos",
        "dotnetcloud.video",
        "dotnetcloud.bookmarks",
        "dotnetcloud.email",
        "dotnetcloud.ai"
    };

    /// <summary>
    /// Optional modules that the demo preset intentionally leaves disabled.
    /// </summary>
    internal static readonly string[] DemoExcludedOptionalModules = new[]
    {
        "dotnetcloud.email",
        "dotnetcloud.ai"
    };

    /// <summary>
    /// Creates the <c>setup</c> command.
    /// </summary>
    public static Command Create()
    {
        var command = new Command("setup", "Interactive first-run setup wizard");
        var beginnerOption = new Option<bool>("--beginner")
        {
            Description = "Use the recommended beginner-friendly setup for a local/home server install"
        };
        var migrateOnlyOption = new Option<bool>("--migrate-only")
        {
            Description = "Apply pending database schema changes and exit. Run this after upgrading to bring the database up to date before starting the service. This is optional — the server applies migrations automatically on startup if you skip it. Equivalent to the standalone 'migrate' command."
        };
        var demoOption = new Option<bool>("--demo")
        {
            Description = "Apply the demo/reverse-proxy preset: self-signed internal HTTPS, public origin, module preset, and Demo Mode enabled"
        };
        var publicDomainOption = new Option<string?>("--public-domain")
        {
            Description = "Public hostname served by the external reverse proxy (required with --demo)"
        };
        var internalHostOption = new Option<string?>("--internal-host")
        {
            Description = "Internal hostname for the self-signed certificate and reverse-proxy origin (required with --demo)"
        };
        var trustedProxyOption = new Option<string[]>("--trusted-proxy")
        {
            Description = "Reverse proxy IP addresses allowed to supply forwarded headers (repeatable or comma-separated, required with --demo)",
            AllowMultipleArgumentsPerToken = true
        };

        command.Options.Add(beginnerOption);
        command.Options.Add(migrateOnlyOption);
        command.Options.Add(demoOption);
        command.Options.Add(publicDomainOption);
        command.Options.Add(internalHostOption);
        command.Options.Add(trustedProxyOption);
        command.SetAction(parseResult =>
        {
            var beginnerMode = parseResult.GetValue(beginnerOption);
            var migrateOnly = parseResult.GetValue(migrateOnlyOption);
            var demoMode = parseResult.GetValue(demoOption);
            var publicDomain = parseResult.GetValue(publicDomainOption)?.Trim();
            var internalHost = parseResult.GetValue(internalHostOption)?.Trim();
            var trustedProxyValues = parseResult.GetValue(trustedProxyOption) ?? [];
            var trustedProxies = trustedProxyValues
                .SelectMany(value => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (beginnerMode && migrateOnly)
            {
                ConsoleOutput.WriteError("--beginner and --migrate-only cannot be used together.");
                return Task.FromResult(1);
            }

            if (demoMode && migrateOnly)
            {
                ConsoleOutput.WriteError("--demo and --migrate-only cannot be used together.");
                return Task.FromResult(1);
            }

            if (demoMode && beginnerMode)
            {
                ConsoleOutput.WriteError("--demo and --beginner cannot be used together.");
                return Task.FromResult(1);
            }

            if (demoMode)
            {
                if (string.IsNullOrWhiteSpace(publicDomain))
                {
                    ConsoleOutput.WriteError("--demo requires --public-domain <hostname>.");
                    return Task.FromResult(1);
                }

                if (string.IsNullOrWhiteSpace(internalHost))
                {
                    ConsoleOutput.WriteError("--demo requires --internal-host <hostname>.");
                    return Task.FromResult(1);
                }

                if (trustedProxies.Count == 0)
                {
                    ConsoleOutput.WriteError("--demo requires at least one --trusted-proxy <ip> address.");
                    return Task.FromResult(1);
                }

                foreach (var proxy in trustedProxies)
                {
                    if (!IPAddress.TryParse(proxy, out _))
                    {
                        ConsoleOutput.WriteError($"Invalid --trusted-proxy address: {proxy}");
                        return Task.FromResult(1);
                    }
                }
            }

            if (migrateOnly)
            {
                return RunMigrateOnlyAsync();
            }

            return RunSetupWizardAsync(beginnerMode, demoMode, publicDomain, internalHost, trustedProxies);
        });
        return command;
    }

    private static async Task<int> RunSetupWizardAsync(
        bool beginnerMode,
        bool demoMode = false,
        string? demoPublicDomain = null,
        string? demoInternalHost = null,
        IReadOnlyList<string>? demoTrustedProxies = null)
    {
        ConsoleOutput.WriteHeader("DotNetCloud Setup Wizard");

        if (demoMode)
        {
            ConsoleOutput.WriteInfo("Demo mode enabled: configuring self-signed internal HTTPS, external reverse-proxy origin, Demo Mode, and the demo module preset.");
            ConsoleOutput.WriteInfo("This keeps the questions short and applies the selected demo defaults.");
            Console.WriteLine();
        }
        else if (beginnerMode)
        {
            ConsoleOutput.WriteInfo("Beginner mode enabled: DotNetCloud will use the recommended local/home-server setup.");
            ConsoleOutput.WriteInfo("This keeps the questions short and applies safe defaults you can change later.");
            Console.WriteLine();
        }

        // Load existing config so previous values become defaults.
        // On first run this returns a fresh CliConfig with built-in defaults.
        var existing = CliConfiguration.ConfigExists() ? CliConfiguration.Load() : null;
        var isRerun = existing?.SetupCompletedAt is not null;

        if (isRerun)
        {
            ConsoleOutput.WriteInfo("Previous configuration detected — previous values shown as defaults.");
            ConsoleOutput.WriteInfo("Press Enter to keep the existing value, or type a new one.");
            Console.WriteLine();
        }

        // Start from existing config (preserves values the wizard doesn't ask about)
        // or a fresh config on first run.
        var config = existing ?? new CliConfig();
        var simplifiedFlow = beginnerMode || demoMode;

        // ───────────────────────────────────────────────
        // Step 1: Database
        // ───────────────────────────────────────────────
        ConsoleOutput.WriteStep(1, TotalSteps, "Database Configuration");
        string? dbPassword = null;

        if (simplifiedFlow)
        {
            config.DatabaseProvider = "PostgreSQL";
            dbPassword = GetOrCreateBeginnerDatabasePassword(config.ConnectionString);
            config.ConnectionString = DatabaseSetupHelper.BuildPostgreSqlConnectionString(
                "localhost",
                DefaultPostgreSqlDatabase,
                DefaultPostgreSqlUser,
                dbPassword);

            ConsoleOutput.WriteInfo("Using local PostgreSQL with automatic setup.");
            ConsoleOutput.WriteDetail("Database", DefaultPostgreSqlDatabase);
            ConsoleOutput.WriteDetail("Database User", DefaultPostgreSqlUser);

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
                && !DatabaseSetupHelper.IsPostgreSqlInstalled())
            {
                Console.WriteLine();
                ConsoleOutput.WriteWarning("PostgreSQL is not installed on this system.");
                if (!ConsoleOutput.PromptConfirm("Install PostgreSQL automatically now?", defaultValue: true))
                {
                    ConsoleOutput.WriteError("Beginner mode needs a local PostgreSQL installation.");
                    ConsoleOutput.WriteInfo("Run setup again without --beginner if you want to use another database server.");
                    return 1;
                }

                if (!DatabaseSetupHelper.InstallPostgreSql())
                {
                    ConsoleOutput.WriteError("PostgreSQL installation failed.");
                    ConsoleOutput.WriteInfo("Install manually: sudo apt-get install postgresql");
                    return 1;
                }
            }
        }
        else
        {
            var previousDbIndex = config.DatabaseProvider switch
            {
                "PostgreSQL" => 0,
                "SqlServer" => 1,
                _ => -1
            };

            var dbChoice = ConsoleOutput.PromptChoice(
                "Select database provider:",
                ["PostgreSQL (recommended)", "SQL Server"],
                defaultIndex: previousDbIndex);

            config.DatabaseProvider = dbChoice switch
            {
                0 => "PostgreSQL",
                1 => "SqlServer",
                _ => "PostgreSQL"
            };

            if (config.DatabaseProvider == "PostgreSQL"
                && RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
                && !DatabaseSetupHelper.IsPostgreSqlInstalled())
            {
                Console.WriteLine();
                ConsoleOutput.WriteWarning("PostgreSQL is not installed on this system.");

                if (ConsoleOutput.PromptConfirm("Install PostgreSQL now?", defaultValue: true))
                {
                    if (!DatabaseSetupHelper.InstallPostgreSql())
                    {
                        ConsoleOutput.WriteError("PostgreSQL installation failed.");
                        ConsoleOutput.WriteInfo("Install manually: sudo apt-get install postgresql");
                        if (!ConsoleOutput.PromptConfirm("Continue setup anyway?"))
                        {
                            return 1;
                        }
                    }
                }
            }

            var providerChanged = previousDbIndex != dbChoice;
            var hasExistingConnStr = !string.IsNullOrWhiteSpace(config.ConnectionString) && !providerChanged;

            if (hasExistingConnStr)
            {
                config.ConnectionString = ConsoleOutput.Prompt("Connection string", config.ConnectionString);
            }
            else
            {
                var inputMode = ConsoleOutput.PromptChoice(
                    "How would you like to configure the database connection?",
                    ["Guided (answer a few simple questions)", "Advanced (enter full connection string)"],
                    defaultIndex: 0);

                if (inputMode == 1)
                {
                    var defaultConnStr = config.DatabaseProvider switch
                    {
                        "PostgreSQL" => "Host=localhost;Database=dotnetcloud;Username=dotnetcloud;Password=yourpassword",
                        "SqlServer" => "Server=localhost;Database=dotnetcloud;User Id=dotnetcloud;Password=yourpassword;TrustServerCertificate=True;MultipleActiveResultSets=True",
                        _ => ""
                    };
                    config.ConnectionString = ConsoleOutput.Prompt("Connection string", defaultConnStr);
                }
                else
                {
                    config.ConnectionString = BuildConnectionStringGuided(config.DatabaseProvider, out dbPassword);
                }
            }
        }

        // Step 2: Verify database connection
        ConsoleOutput.WriteStep(2, TotalSteps, "Verifying Database Connection");
        var canConnect = await VerifyDatabaseConnectionAsync(config);
        if (!canConnect)
        {
            ConsoleOutput.WriteError("Could not connect to the database.");

            // If PostgreSQL on Linux with guided mode, offer to create the DB
            if (config.DatabaseProvider == "PostgreSQL"
                && RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
                && dbPassword is not null)
            {
                Console.WriteLine();
                ConsoleOutput.WriteInfo(simplifiedFlow
                    ? "Setting up the local DotNetCloud database automatically."
                    : "The database or user may not exist yet.");

                if (simplifiedFlow || ConsoleOutput.PromptConfirm("Set up the database and user now (updates the password to match — does not delete existing data)?", defaultValue: true))
                {
                    var parts = ParseConnectionString(config.ConnectionString);
                    var dbName = parts.GetValueOrDefault("database", DefaultPostgreSqlDatabase);
                    var dbUser = parts.GetValueOrDefault("username", DefaultPostgreSqlUser);

                    if (DatabaseSetupHelper.CreatePostgreSqlDatabase(dbName, dbUser, dbPassword))
                    {
                        ConsoleOutput.WriteSuccess("Database and user created successfully.");
                        canConnect = await VerifyDatabaseConnectionAsync(config);
                    }
                    else
                    {
                        ConsoleOutput.WriteWarning("Automatic database creation failed.");
                        ConsoleOutput.WriteInfo("Create manually:");
                        Console.WriteLine($"    sudo -u postgres createuser {dbUser}");
                        Console.WriteLine($"    sudo -u postgres createdb -O {dbUser} {dbName}");
                        Console.WriteLine($"    sudo -u postgres psql -c \"ALTER USER {dbUser} PASSWORD '<password>';\"");

                        if (simplifiedFlow)
                        {
                            return 1;
                        }
                    }
                }
            }

            if (!canConnect && simplifiedFlow)
            {
                ConsoleOutput.WriteError("DotNetCloud could not finish the recommended local database setup.");
                ConsoleOutput.WriteInfo("Fix PostgreSQL, then re-run: sudo dotnetcloud setup --beginner");
                return 1;
            }

            if (!canConnect)
            {
                ConsoleOutput.WriteWarning("The database connection still isn't working.");
                ConsoleOutput.WriteInfo("DotNetCloud will NOT start until the configured credentials match the database.");
                if (!ConsoleOutput.PromptConfirm("Continue anyway and save this broken database configuration?", defaultValue: false))
                {
                    return 1;
                }
            }

            if (canConnect)
            {
                ConsoleOutput.WriteSuccess("Database connection verified.");
            }
        }
        else
        {
            ConsoleOutput.WriteSuccess("Database connection verified.");
        }

        // ───────────────────────────────────────────────
        // Step 3: Admin user
        // ───────────────────────────────────────────────
        ConsoleOutput.WriteStep(3, TotalSteps, "Admin User Configuration");
        Console.WriteLine();
        ConsoleOutput.WriteInfo("Choose a username for your admin account. This is what you will use to sign in.");
        ConsoleOutput.WriteInfo("Allowed characters: letters, digits, '-', '.', '_' (e.g. Bill.Jones, pat123).");
        config.AdminUsername = ConsoleOutput.Prompt("Admin username", config.AdminUsername);

        Console.WriteLine();
        ConsoleOutput.WriteInfo("Enter the admin email address (optional). Leave blank if the account has none.");
        config.AdminEmail = ConsoleOutput.Prompt("Admin email (optional)", config.AdminEmail ?? "");
        if (string.IsNullOrWhiteSpace(config.AdminEmail))
        {
            config.AdminEmail = null;
        }

        // Password entry with retry loop and strength validation
        Console.WriteLine();
        ConsoleOutput.WriteInfo("Choose a strong password for your admin account.");
        ConsoleOutput.WriteInfo("This is NOT the same as the database password you entered earlier.");
        Console.WriteLine();

        string adminPassword;
        while (true)
        {
            adminPassword = ConsoleOutput.PromptPassword("Admin password");

            // Validate strength (silently rejects if it matches the DB password)
            var validationError = PasswordValidator.Validate(adminPassword, dbPassword ?? "");
            if (validationError is not null)
            {
                ConsoleOutput.WriteError(validationError);
                ConsoleOutput.WriteInfo("Please try again.");
                Console.WriteLine();
                continue;
            }

            var confirmPassword = ConsoleOutput.PromptPassword("Confirm admin password");
            if (adminPassword != confirmPassword)
            {
                ConsoleOutput.WriteError("Passwords do not match. Please try again.");
                Console.WriteLine();
                continue;
            }

            break;
        }

        // ───────────────────────────────────────────────
        // Step 4: MFA setup prompt
        // ───────────────────────────────────────────────
        ConsoleOutput.WriteStep(4, TotalSteps, "Multi-Factor Authentication");
        config.EnableAdminMfa = PromptTotpWithHelp();
        if (config.EnableAdminMfa)
        {
            ConsoleOutput.WriteInfo("MFA will be configured on first login via the web UI.");
        }

        // ───────────────────────────────────────────────
        // Step 5: Organization
        // ───────────────────────────────────────────────
        ConsoleOutput.WriteStep(5, TotalSteps, "Organization Setup");
        config.OrganizationName = ConsoleOutput.Prompt(
            "Organization name",
            !string.IsNullOrWhiteSpace(config.OrganizationName) ? config.OrganizationName : "My Organization");

        // ───────────────────────────────────────────────
        // Step 6: TLS/HTTPS
        // ───────────────────────────────────────────────
        ConsoleOutput.WriteStep(6, TotalSteps, "TLS/HTTPS Configuration");

        if (demoMode)
        {
            ApplyDemoPreset(config, demoPublicDomain!, demoInternalHost!, demoTrustedProxies);
            ConsoleOutput.WriteInfo("Using the demo/reverse-proxy preset.");
            ConsoleOutput.WriteDetail("Public URL", $"https://{config.LetsEncryptDomain}");
            ConsoleOutput.WriteDetail("Internal HTTPS URL", $"https://{config.SelfSignedTlsHost}:{config.HttpsPort}");
            ConsoleOutput.WriteDetail("Trusted reverse proxy", string.Join(", ", config.ReverseProxy.KnownProxies));
            ConsoleOutput.WriteDetail("Demo Mode", "Enabled");
            ConsoleOutput.WriteInfo("TLS for the public domain is handled by the external reverse proxy.");
        }
        else if (beginnerMode)
        {
            var deploymentChoice = ConsoleOutput.PromptChoice(
                "How will people access DotNetCloud?",
                [
                    "Private home/LAN or local test install (recommended)",
                    "Public internet with a real domain name behind a reverse proxy (recommended)",
                    "Public internet directly on this DotNetCloud server"
                ],
                defaultIndex: GetDefaultBeginnerDeploymentChoice(config));

            if (deploymentChoice == 0)
            {
                config.EnableHttps = true;
                config.HttpsPort = config.HttpsPort > 0 ? config.HttpsPort : 5443;
                config.HttpPort = config.HttpPort > 0 ? config.HttpPort : 5080;
                config.UseLetsEncrypt = false;
                config.UseSelfSignedTls = true;
                config.LetsEncryptDomain = null;
                config.SelfSignedTlsHost = GetDefaultBeginnerTlsHost(config);
                config.TlsCertificatePath = GetDefaultSelfSignedCertificatePath(config, config.TlsCertificatePath);

                ConsoleOutput.WriteInfo("Using HTTPS with a self-signed certificate for a private/home-server install.");
                ConsoleOutput.WriteDetail("HTTPS URL", $"https://{config.SelfSignedTlsHost}:{config.HttpsPort}");
                ConsoleOutput.WriteDetail("Fallback HTTP URL", $"http://localhost:{config.HttpPort}");
                ConsoleOutput.WriteInfo("You can switch to a public-domain setup later if you publish DotNetCloud on the internet.");
            }
            else if (deploymentChoice == 1)
            {
                config.EnableHttps = false;
                config.HttpPort = config.HttpPort > 0 ? config.HttpPort : 5080;
                config.UseLetsEncrypt = false;
                config.UseSelfSignedTls = false;
                config.SelfSignedTlsHost = null;
                config.TlsCertificatePath = null;
                config.LetsEncryptDomain = ConsoleOutput.Prompt(
                    "Public domain name (for example cloud.example.com)",
                    config.LetsEncryptDomain);

                ConsoleOutput.WriteInfo("Using reverse-proxy mode for a public-domain install.");
                ConsoleOutput.WriteDetail("Public URL", $"https://{config.LetsEncryptDomain}");
                ConsoleOutput.WriteDetail("Internal DotNetCloud URL", $"http://localhost:{config.HttpPort}");
                ConsoleOutput.WriteInfo("DotNetCloud will run locally over HTTP so you can place nginx, Apache, Caddy, or another reverse proxy in front of it.");
                ConsoleOutput.WriteInfo("TLS for the public domain should be handled by the reverse proxy.");
                ConsoleOutput.WriteInfo("This is recommended for most public installs because the reverse proxy can manage ports 80/443, TLS renewal, and headers for you.");
            }
            else
            {
                config.EnableHttps = true;
                config.HttpsPort = config.HttpsPort > 0 ? config.HttpsPort : 5443;
                config.HttpPort = config.HttpPort > 0 ? config.HttpPort : 5080;
                config.UseLetsEncrypt = false;
                config.UseSelfSignedTls = false;
                config.LetsEncryptDomain = ConsoleOutput.Prompt(
                    "Public domain name (for example cloud.example.com)",
                    config.LetsEncryptDomain);
                config.TlsCertificatePath = ConsoleOutput.Prompt(
                    "Path to your public TLS certificate file (PFX)",
                    config.TlsCertificatePath ?? "");

                ConsoleOutput.WriteInfo("Using direct public mode on the DotNetCloud server itself.");
                ConsoleOutput.WriteDetail("Public URL", $"https://{config.LetsEncryptDomain}:{config.HttpsPort}");
                ConsoleOutput.WriteDetail("TLS Certificate", config.TlsCertificatePath);
                ConsoleOutput.WriteInfo("Use this only if you already have a certificate file for the domain and want DotNetCloud to serve HTTPS directly.");
                ConsoleOutput.WriteInfo("A reverse proxy is still recommended for most public installs because it simplifies ports 80/443, certificate renewal, and future services on the same machine.");
            }
        }
        else
        {
            config.EnableHttps = ConsoleOutput.PromptConfirm("Enable HTTPS?", defaultValue: config.EnableHttps);

            if (config.EnableHttps)
            {
                config.HttpsPort = int.TryParse(
                    ConsoleOutput.Prompt("HTTPS port", config.HttpsPort.ToString()),
                    out var httpsPort) ? httpsPort : 5443;

                var tlsModeDefaultIndex = config.UseLetsEncrypt
                    ? 0
                    : config.UseSelfSignedTls
                        ? 1
                        : HasExistingCertificate(config) ? 2 : 1;

                var tlsModeChoice = ConsoleOutput.PromptChoice(
                    "TLS certificate mode:",
                    [
                        "Public internet (Let's Encrypt automatic certificates)",
                        "Private testing (generate self-signed certificate)",
                        "Use existing certificate file (PFX/PEM)"
                    ],
                    defaultIndex: tlsModeDefaultIndex);

                if (tlsModeChoice == 0)
                {
                    config.UseLetsEncrypt = true;
                    config.UseSelfSignedTls = false;
                    config.LetsEncryptDomain = ConsoleOutput.Prompt(
                        "Domain name (e.g., cloud.example.com)",
                        config.LetsEncryptDomain);
                }
                else if (tlsModeChoice == 1)
                {
                    config.UseLetsEncrypt = false;
                    config.UseSelfSignedTls = true;
                    config.LetsEncryptDomain = null;

                    var defaultSelfSignedHost = !string.IsNullOrWhiteSpace(config.SelfSignedTlsHost)
                        ? config.SelfSignedTlsHost
                        : Environment.MachineName;

                    config.SelfSignedTlsHost = ConsoleOutput.Prompt(
                        "Hostname/IP for private certificate (LAN name or local IP)",
                        defaultSelfSignedHost);

                    config.TlsCertificatePath = GetDefaultSelfSignedCertificatePath(config, config.TlsCertificatePath);
                }
                else
                {
                    config.UseLetsEncrypt = false;
                    config.UseSelfSignedTls = false;
                    config.LetsEncryptDomain = null;
                    config.SelfSignedTlsHost = null;
                    config.TlsCertificatePath = ConsoleOutput.Prompt(
                        "Path to TLS certificate (PFX or PEM)",
                        config.TlsCertificatePath ?? "");
                }
            }

            config.HttpPort = int.TryParse(
                ConsoleOutput.Prompt("HTTP port", config.HttpPort.ToString()),
                out var httpPort) ? httpPort : 5080;
        }

        // ───────────────────────────────────────────────
        // Step 7: Module selection
        // ───────────────────────────────────────────────
        ConsoleOutput.WriteStep(7, TotalSteps, "Module Selection");

        // Required modules (Files, Chat, Contacts, Calendar, Notes, About and the out-of-process
        // extraction worker) are always enabled; RequiredModules.ModuleIds is the source of truth.
        var requiredModules = DotNetCloud.Core.Modules.RequiredModules.ModuleIds;
        var optionalModules = OptionalModules;

        if (demoMode)
        {
            ApplyDemoModules(config);
            ConsoleOutput.WriteInfo($"Demo preset modules: {string.Join(", ", config.EnabledModules)}");
            ConsoleOutput.WriteInfo("Email and AI modules are intentionally excluded from the demo preset.");
        }
        else
        {
            var previouslyEnabled = config.EnabledModules.ToHashSet(StringComparer.OrdinalIgnoreCase);
            config.EnabledModules.Clear();

            foreach (var moduleId in requiredModules)
            {
                config.EnabledModules.Add(moduleId);
            }

            ConsoleOutput.WriteInfo($"Required modules (always enabled): {string.Join(", ", requiredModules)}");

            if (beginnerMode)
            {
                ConsoleOutput.WriteInfo("Keeping the first install simple: only the required modules are enabled.");
                ConsoleOutput.WriteInfo("Optional modules (Tracks, Music, Photos, Video, Bookmarks, Email, AI) can be enabled later from the admin UI.");
            }
            else if (optionalModules.Length > 0)
            {
                ConsoleOutput.WriteInfo("Select optional modules to enable (more can be enabled later):");
                foreach (var moduleId in optionalModules)
                {
                    var wasEnabled = previouslyEnabled.Contains(moduleId);

                    if (ConsoleOutput.PromptConfirm($"  Enable {moduleId}?", defaultValue: wasEnabled))
                    {
                        config.EnabledModules.Add(moduleId);
                    }
                }
            }
        }

        // ───────────────────────────────────────────────
        // Step 8: Data directories
        // ───────────────────────────────────────────────
        ConsoleOutput.WriteStep(8, TotalSteps, "Data Directories");

        var customizeDirs = simplifiedFlow
            ? false
            : ConsoleOutput.PromptConfirm("Customize data directories?");
        if (customizeDirs)
        {
            config.DataDirectory = ConsoleOutput.Prompt("Data directory", config.DataDirectory);
            config.LogDirectory = ConsoleOutput.Prompt("Log directory", config.LogDirectory);
            config.BackupDirectory = ConsoleOutput.Prompt("Backup directory", config.BackupDirectory);
        }
        else
        {
            ConsoleOutput.WriteInfo("Using default directories:");
            ConsoleOutput.WriteDetail("Data", config.DataDirectory);
            ConsoleOutput.WriteDetail("Logs", config.LogDirectory);
            ConsoleOutput.WriteDetail("Backups", config.BackupDirectory);
            Console.WriteLine();

            if (CliConfiguration.IsSystemInstall)
            {
                ConsoleOutput.WriteInfo("These follow the Linux Filesystem Hierarchy Standard (FHS):");
                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.WriteLine("    /var/lib/dotnetcloud  — Persistent data (files, database dumps)");
                Console.WriteLine("    /var/log/dotnetcloud  — Log files (rotated automatically)");
                Console.WriteLine("    /var/lib/dotnetcloud/backups — Scheduled and manual backups");
                Console.ResetColor();
            }
            else
            {
                ConsoleOutput.WriteInfo("Stored under your user profile (portable, no root required).");
            }
        }

        // ───────────────────────────────────────────────
        // Step 9: Collabora Online / document editing
        // ───────────────────────────────────────────────
        ConsoleOutput.WriteStep(9, TotalSteps, "Collabora Online (Document Editing)");
        ConsoleOutput.WriteInfo("Collabora Online enables in-browser editing of Word, Excel, and PowerPoint files.");

        if (demoMode)
        {
            config.CollaboraMode = "BuiltIn";
            ConsoleOutput.WriteSuccess("Collabora CODE will be installed automatically for in-browser document editing.");
            ConsoleOutput.WriteInfo("The demo installer installs and configures built-in Collabora CODE automatically.");
            ConsoleOutput.WriteInfo("If installation fails, retry with: sudo dotnetcloud collabora-install");
        }
        else if (config.EnabledModules.Contains("dotnetcloud.files"))
        {
            if (beginnerMode)
            {
                config.CollaboraMode = "BuiltIn";
                ConsoleOutput.WriteSuccess("Collabora CODE will be installed automatically for in-browser document editing.");
                ConsoleOutput.WriteInfo("CODE supports ~10-20 concurrent editors. Upgrade to a paid Collabora Online");
                ConsoleOutput.WriteInfo("license and switch to External mode later for unlimited concurrent users.");
                ConsoleOutput.WriteInfo("If installation fails, retry with: sudo dotnetcloud collabora-install");
            }
            else
            {
                var previousCollabora = config.CollaboraMode is "BuiltIn" or "External";
                var enableCollabora = ConsoleOutput.PromptConfirm(
                    "Enable Collabora Online document editing?",
                    defaultValue: previousCollabora);

                if (enableCollabora)
                {
                    var previousCollaboraIndex = config.CollaboraMode switch
                    {
                        "BuiltIn" => 0,
                        "External" => 1,
                        _ => -1
                    };

                    var collaboraChoice = ConsoleOutput.PromptChoice(
                        "Collabora Online installation:",
                        [
                            "Install built-in Collabora CODE (free, ~20 concurrent editors)",
                            "Connect to an external Collabora Online server (paid/unlimited users)"
                        ],
                        defaultIndex: previousCollaboraIndex);

                    if (collaboraChoice == 0)
                    {
                        config.CollaboraMode = "BuiltIn";
                        ConsoleOutput.WriteSuccess("Collabora CODE will be installed automatically.");
                        ConsoleOutput.WriteInfo("CODE supports ~10-20 concurrent editors. Need more? Upgrade to a");
                        ConsoleOutput.WriteInfo("paid Collabora Online license and switch to External mode later.");
                        ConsoleOutput.WriteInfo("If installation fails later, you can retry with:");
                        Console.WriteLine("    sudo dotnetcloud collabora-install");
                        ConsoleOutput.WriteInfo("Or skip it entirely — document editing is optional.");
                        ConsoleOutput.WriteInfo("You can always enable it later in the admin settings.");
                    }
                    else
                    {
                        config.CollaboraMode = "External";
                        config.CollaboraUrl = ConsoleOutput.Prompt(
                            "Collabora Online server URL",
                            !string.IsNullOrWhiteSpace(config.CollaboraUrl)
                                ? config.CollaboraUrl
                                : "https://collabora.example.com");

                        ConsoleOutput.WriteInfo("Make sure the Collabora server can reach this DotNetCloud instance");
                        ConsoleOutput.WriteInfo("over the network (for WOPI file access).");
                    }
                }
                else
                {
                    config.CollaboraMode = "None";
                    ConsoleOutput.WriteInfo("You can enable document editing later via the admin UI");
                    ConsoleOutput.WriteInfo("or by running: sudo dotnetcloud collabora-install");
                }
            }
        }
        else
        {
            ConsoleOutput.WriteInfo("Skipped (dotnetcloud.files module not enabled).");
            ConsoleOutput.WriteInfo("Enable the Files module first, then run setup again to configure Collabora.");
        }

        // ═══════════════════════════════════════════════
        // Summary
        // ═══════════════════════════════════════════════
        Console.WriteLine();
        ConsoleOutput.WriteHeader("Configuration Summary");
        if (demoMode)
        {
            ConsoleOutput.WriteDetail("Setup Mode", "Demo (external reverse proxy, Demo Mode enabled)");
            ConsoleOutput.WriteDetail("Public URL", $"https://{config.LetsEncryptDomain}");
            ConsoleOutput.WriteDetail("Internal HTTPS URL", $"https://{config.SelfSignedTlsHost}:{config.HttpsPort}");
            ConsoleOutput.WriteDetail("Trusted Reverse Proxy", string.Join(", ", config.ReverseProxy.KnownProxies));
        }
        else if (beginnerMode)
        {
            ConsoleOutput.WriteDetail("Setup Mode", "Beginner (recommended local/home-server install)");
        }
        ConsoleOutput.WriteDetail("Database", config.DatabaseProvider);
        ConsoleOutput.WriteDetail("Connection", MaskConnectionString(config.ConnectionString));
        ConsoleOutput.WriteDetail("Admin Username", config.AdminUsername ?? "(not set)");
        ConsoleOutput.WriteDetail("Admin Email", config.AdminEmail ?? "(none)");
        ConsoleOutput.WriteDetail("Organization", config.OrganizationName ?? "(not set)");
        ConsoleOutput.WriteDetail("HTTPS", config.EnableHttps ? $"Enabled (port {config.HttpsPort})" : "Disabled");
        if (config.EnableHttps)
        {
            var tlsMode = config.UseLetsEncrypt
                ? "Let's Encrypt (public)"
                : config.UseSelfSignedTls ? "Self-signed (private testing)" : "Existing certificate";
            ConsoleOutput.WriteDetail("TLS Mode", tlsMode);
        }
        ConsoleOutput.WriteDetail("HTTP Port", config.HttpPort.ToString());
        ConsoleOutput.WriteDetail("Modules", config.EnabledModules.Count > 0
            ? string.Join(", ", config.EnabledModules) : "(none)");
        ConsoleOutput.WriteDetail("Data Dir", config.DataDirectory);
        ConsoleOutput.WriteDetail("Log Dir", config.LogDirectory);
        ConsoleOutput.WriteDetail("Backup Dir", config.BackupDirectory);
        ConsoleOutput.WriteDetail("Collabora", config.CollaboraMode switch
        {
            "BuiltIn" => "Built-in CODE (auto-installed)",
            "External" => $"External ({config.CollaboraUrl})",
            _ => "Disabled"
        });

        Console.WriteLine();
        if (!ConsoleOutput.PromptConfirm("Save this configuration?", defaultValue: true))
        {
            ConsoleOutput.WriteInfo("Setup cancelled.");
            return 0;
        }

        // ═══════════════════════════════════════════════
        // Save & post-setup
        // ═══════════════════════════════════════════════
        config.SetupCompletedAt = DateTime.UtcNow;
        config.ConfigSchemaVersion = CliConfiguration.CurrentConfigSchemaVersion;

        // Persist a stable WOPI token signing key for Collabora document editing.
        // The server can generate one at startup, but it cannot persist it
        // (config.json is root-owned and not writable by the service user), so
        // setup writes it once here as root. Without this, the key would change
        // on every service restart and invalidate in-flight Collabora tokens.
        if (string.IsNullOrWhiteSpace(config.WopiTokenSigningKey)
            && config.CollaboraMode is "BuiltIn" or "External")
        {
            config.WopiTokenSigningKey = GenerateWopiTokenSigningKey();
        }

        try
        {
            CliConfiguration.Save(config);
        }
        catch (UnauthorizedAccessException)
        {
            Console.WriteLine();
            ConsoleOutput.WriteError(
                $"Permission denied writing to '{CliConfiguration.GetConfigFilePath()}'.");
            ConsoleOutput.WriteInfo("Re-run with sudo: sudo dotnetcloud setup");
            return 1;
        }

        ConsoleOutput.WriteSuccess($"Configuration saved to {CliConfiguration.GetConfigFilePath()}");

        // Ensure the dotnetcloud service user can read config.json on system
        // installs (setup runs as root, so the file would otherwise be root-only).
        EnsureConfigFilePermissions();

        // Write a one-time seed file with the admin password.
        // The server reads and deletes this file on first startup.
        // It is never persisted in config.json.
        var seedFilePath = Path.Combine(CliConfiguration.GetConfigDirectory(), ".admin-seed");
        try
        {
            File.WriteAllText(seedFilePath, adminPassword);

            // Restrict permissions on Linux so only root/service user can read it.
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(seedFilePath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);

                // Change ownership to the service user so the server process can read it.
                SystemdServiceHelper.FixOwnership(seedFilePath);
            }
        }
        catch (Exception ex)
        {
            ConsoleOutput.WriteWarning($"Could not write seed file: {ex.Message}");
            ConsoleOutput.WriteInfo("The admin user will need to be created manually.");
        }

        // Create directories
        try
        {
            Directory.CreateDirectory(config.DataDirectory);
            Directory.CreateDirectory(config.LogDirectory);
            Directory.CreateDirectory(config.BackupDirectory);
            SystemdServiceHelper.FixDirectoryOwnership(config.LogDirectory);
        }
        catch (UnauthorizedAccessException)
        {
            Console.WriteLine();
            ConsoleOutput.WriteError("Permission denied creating data directories.");
            ConsoleOutput.WriteInfo("Re-run with sudo: sudo dotnetcloud setup");
            ConsoleOutput.WriteInfo("Your previous answers will be pre-filled.");
            return 1;
        }

        ConsoleOutput.WriteSuccess("Data directories created.");

        if (!await EnsureTlsCertificateIfNeeded(config))
        {
            return 1;
        }

        // Harden the systemd service now that setup is complete, or repair a hardened unit whose
        // ReadWritePaths predates the modules directory.
        if (SystemdServiceHelper.ApplyHardening())
        {
            ConsoleOutput.WriteSuccess("Systemd service unit updated (hardening and ReadWritePaths).");
        }

        // Admin-UI module installs stage and swap under the modules directory; the service account
        // must own it and the hidden working roots (a root-run CLI install creates them root-owned).
        if (SystemdServiceHelper.EnsureModuleDirectoriesWritable())
        {
            ConsoleOutput.WriteSuccess("Module install directories owned by the dotnetcloud service user.");
        }

        // Apply core migrations, sync the module registry, and create module schemas
        // BEFORE the service first starts. The server also migrates on startup, but
        // running it here makes the very first boot deterministic: module hosts never
        // race a not-yet-created schema (tracks/music crashed with 42P01 on a fresh
        // database) and the module registry is populated before the service starts.
        // Non-fatal — if it reports errors the server retries migrations on startup.
        Console.WriteLine();
        ConsoleOutput.WriteInfo("Applying database migrations before first start...");
        var databaseSetupExit = await ApplyDatabaseMigrationsAsync(config);
        if (databaseSetupExit != 0)
        {
            ConsoleOutput.WriteWarning("Database migration step reported errors. The server will retry migrations on startup.");
        }

        if (demoMode)
        {
            var demoSettingError = databaseSetupExit != 0
                ? "Database migrations did not complete."
                : await EnableDemoModeSettingAsync(config);
            if (demoSettingError is not null)
            {
                ConsoleOutput.WriteError($"Demo Mode could not be enabled: {demoSettingError}");
                ConsoleOutput.WriteInfo("Fix the database and re-run the setup wizard.");
                return 1;
            }

            ConsoleOutput.WriteSuccess("Demo Mode enabled (self-registered accounts become restricted trial accounts).");
        }

        // Isolated module data stores need engine-level privileges (PostgreSQL CREATEROLE /
        // SQL Server partial containment). Report any gap now, with the exact remediation
        // statement, instead of letting the first non-required module fail with
        // ModuleDataStore.Status = Error after the service starts.
        await ReportDataStorePrerequisitesAsync();

        // Start the service
        Console.WriteLine();
        var serviceStarted = false;
        if (SystemdServiceHelper.ServiceFileExists())
        {
            ConsoleOutput.WriteInfo("Starting DotNetCloud service...");
            if (SystemdServiceHelper.EnableAndStart())
            {
                serviceStarted = true;

                // Wait for health check
                ConsoleOutput.WriteInfo("Waiting for server to become healthy...");
                var healthy = await WaitForHealthAsync(config, timeoutSeconds: 30);
                if (healthy)
                {
                    ConsoleOutput.WriteSuccess("Server is healthy!");
                }
                else
                {
                    ConsoleOutput.WriteWarning("Server started but health check is not responding yet.");
                    ConsoleOutput.WriteInfo("It may still be running migrations. Check with:");
                    Console.WriteLine("    sudo systemctl status dotnetcloud");
                    Console.WriteLine("    sudo journalctl -u dotnetcloud -f");
                }
            }
            else
            {
                ConsoleOutput.WriteWarning("Could not start the service automatically.");
                ConsoleOutput.WriteInfo("Start manually: sudo systemctl start dotnetcloud");
                ConsoleOutput.WriteInfo("Check logs: sudo journalctl -u dotnetcloud -f");
            }
        }
        else
        {
            ConsoleOutput.WriteInfo("Start the server with: dotnetcloud start");
        }

        // The module registry was already synced during the pre-start migration
        // step above. Only re-sync here as a fallback when that step reported
        // errors and the server may have completed the sync on its own instead.
        if (databaseSetupExit != 0)
        {
            await SyncEnabledModulesToDatabaseAsync(config);
        }

        // Write runtime environment file with admin credentials and Collabora settings.
        // This is consumed by the systemd unit's EnvironmentFile directive.
        CertRenewCommand.WriteEnvironmentFile(config);

        // Provision Collabora Online certs if running in BuiltIn mode
        if (string.Equals(config.CollaboraMode, "BuiltIn", StringComparison.OrdinalIgnoreCase))
        {
            CertRenewCommand.ProvisionCollaboraCertsFromConfig(config);
        }

        // Show login URL
        var loginUrl = BuildLoginUrl(config);
        Console.WriteLine();
        ConsoleOutput.WriteHeader("Setup Complete!");
        ConsoleOutput.WriteInfo("Open your browser and log in at:");
        Console.WriteLine();
        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine($"    {loginUrl}");
        Console.ResetColor();
        Console.WriteLine();
        ConsoleOutput.WriteInfo($"Login username: {config.AdminUsername}");
        ConsoleOutput.WriteInfo("Login password: the admin password you chose during this setup");
        Console.WriteLine();

        if (demoMode)
        {
            WriteDemoCompletionSummary(config, loginUrl, serviceStarted);
        }
        else if (beginnerMode)
        {
            WriteBeginnerCompletionSummary(config, loginUrl, serviceStarted);
        }

        // Firewall & network guidance
        if (serviceStarted)
        {
            FirewallHelper.ShowNetworkGuidance(
                config.HttpPort,
                config.EnableHttps ? config.HttpsPort : null,
                config.EnableHttps);
        }

        return 0;
    }

    /// <summary>
    /// Checks the engine prerequisites for sandboxed module data stores and prints the exact
    /// remediation statement when one is missing.
    /// </summary>
    /// <remarks>
    /// Setup must stay successful even when the check cannot run (for example a database that is
    /// reachable but reports an unexpected engine version); the server re-checks at provisioning
    /// time and records <c>ModuleDataStore.Status = Error</c> with the same text.
    /// </remarks>
    /// <returns>A task that completes when the report has been written.</returns>
    internal static async Task ReportDataStorePrerequisitesAsync()
    {
        await using var provider = ServiceProviderFactory.CreateForDataStore();
        if (provider is null)
        {
            return;
        }

        try
        {
            using var scope = provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

            var nonRequiredModules = await db.InstalledModules
                .AsNoTracking()
                .CountAsync(m => !m.IsRequired);

            if (nonRequiredModules == 0)
            {
                return;
            }

            var provisioning = scope.ServiceProvider.GetRequiredService<IModuleDataStoreProvisioningService>();
            var prerequisites = await provisioning.CheckPrerequisitesAsync();

            if (prerequisites.IsSatisfied)
            {
                ConsoleOutput.WriteSuccess(
                    "Module data-store provisioning prerequisites satisfied (isolated module schemas can be created).");
                return;
            }

            ConsoleOutput.WriteWarning(
                "Module data-store provisioning prerequisites are NOT satisfied. Non-required modules " +
                "stay stopped until this is fixed:");

            foreach (var error in prerequisites.Errors)
            {
                ConsoleOutput.WriteWarning(error);
            }

            ConsoleOutput.WriteInfo("Re-check with: dotnetcloud datastore preflight");
        }
        catch (Exception ex)
        {
            // The message can echo parts of the connection string; mask any credential segment.
            var detail = string.IsNullOrWhiteSpace(ex.Message)
                ? ex.GetType().Name
                : MaskConnectionString(ex.Message);

            ConsoleOutput.WriteWarning($"Could not check module data-store prerequisites: {detail}");
            ConsoleOutput.WriteInfo("The server re-checks during module provisioning. Check later with: dotnetcloud datastore preflight");
        }
    }

    /// <summary>
    /// Non-interactive database migration and module registry sync.
    /// Applies pending core migrations, syncs the enabled module list,
    /// and ensures module schemas are created or migrated.
    /// </summary>
    internal static async Task<int> RunMigrateOnlyAsync()
    {
        ConsoleOutput.WriteHeader("DotNetCloud Database Migration");

        if (!CliConfiguration.ConfigExists())
        {
            ConsoleOutput.WriteError("No configuration found. Run 'dotnetcloud setup --beginner' first.");
            return 1;
        }

        var config = CliConfiguration.Load();

        return await ApplyDatabaseMigrationsAsync(config);
    }

    /// <summary>
    /// Applies pending core migrations, syncs the enabled-module registry, and
    /// ensures module schemas are created/migrated for every enabled module.
    /// Shared by the migrate-only command and by the setup wizard, which runs it
    /// against the freshly created database BEFORE the service first starts so
    /// the first boot is deterministic (module hosts never race a schema that the
    /// server has not created yet).
    /// </summary>
    private static async Task<int> ApplyDatabaseMigrationsAsync(CliConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.ConnectionString))
        {
            ConsoleOutput.WriteError("No database connection string configured.");
            return 1;
        }

        if (!TryGetConfiguredProvider(config, out var databaseProvider))
        {
            ConsoleOutput.WriteError("No valid database provider configured. Run 'dotnetcloud setup' again.");
            return 1;
        }

        await using var provider = ServiceProviderFactory.CreateFromConnectionString(config.ConnectionString, databaseProvider);
        if (provider is null)
        {
            ConsoleOutput.WriteError("Could not connect to the database. Check your connection string.");
            return 1;
        }

        try
        {
            using var scope = provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DotNetCloud.Core.Data.Context.CoreDbContext>();

            ConsoleOutput.WriteInfo("Applying core database migrations...");
            var pending = await db.Database.GetPendingMigrationsAsync();
            if (pending.Any())
            {
                ConsoleOutput.WriteInfo($"Found {pending.Count()} pending migration(s).");
                await db.Database.MigrateAsync();
                ConsoleOutput.WriteSuccess("Core database migrations applied.");
            }
            else
            {
                ConsoleOutput.WriteSuccess("Core database is up to date (no pending migrations).");
            }
        }
        catch (Exception ex)
        {
            ConsoleOutput.WriteError($"Database migration failed: {ex.Message}");
            return 1;
        }

        await SyncEnabledModulesToDatabaseAsync(config);

        // Ensure module schemas are created or migrated for all enabled modules.
        try
        {
            var schemaService = provider.GetRequiredService<DotNetCloud.Core.Data.Services.ModuleSchemaService>();

            using var scope = provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DotNetCloud.Core.Data.Context.CoreDbContext>();
            var installedModules = await db.InstalledModules
                .Where(m => m.Status == "Enabled")
                .ToListAsync();

            foreach (var module in installedModules)
            {
                ConsoleOutput.WriteInfo($"Ensuring schema for module {module.ModuleId}...");
                await schemaService.EnsureModuleSchemaAsync(module.ModuleId);
            }

            ConsoleOutput.WriteSuccess("Module schemas initialized.");
        }
        catch (Exception ex)
        {
            ConsoleOutput.WriteWarning($"Module schema initialization failed: {ex.Message}");
            ConsoleOutput.WriteInfo("Module schemas will be initialized on server startup.");
        }

        ConsoleOutput.WriteSuccess("Database migration complete.");

        return 0;
    }

    /// <summary>
    /// Applies the demo/reverse-proxy setup preset to <paramref name="config"/>.
    /// </summary>
    internal static void ApplyDemoPreset(
        CliConfig config,
        string publicDomain,
        string internalHost,
        IEnumerable<string>? trustedProxies)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentException.ThrowIfNullOrWhiteSpace(publicDomain);
        ArgumentException.ThrowIfNullOrWhiteSpace(internalHost);

        config.EnableHttps = true;
        config.HttpPort = 5080;
        config.HttpsPort = 5443;
        config.UseLetsEncrypt = false;
        config.UseSelfSignedTls = true;
        config.SelfSignedTlsHost = internalHost.Trim();
        config.LetsEncryptDomain = publicDomain.Trim();
        config.TlsCertificatePath = GetDefaultSelfSignedCertificatePath(config, config.TlsCertificatePath);
        config.CollaboraMode = "BuiltIn";

        config.ReverseProxy ??= new CliReverseProxyConfig();
        config.ReverseProxy.KnownProxies = (trustedProxies ?? [])
            .Select(proxy => proxy?.Trim())
            .Where(proxy => !string.IsNullOrWhiteSpace(proxy) && IPAddress.TryParse(proxy, out _))
            .Select(proxy => proxy!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        ApplyDemoModules(config);
    }

    /// <summary>
    /// Applies the demo module preset: all required modules plus every optional module except
    /// Email and AI.
    /// </summary>
    internal static void ApplyDemoModules(CliConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        config.EnabledModules.Clear();
        foreach (var moduleId in DotNetCloud.Core.Modules.RequiredModules.ModuleIds)
        {
            config.EnabledModules.Add(moduleId);
        }

        foreach (var moduleId in OptionalModules)
        {
            if (!DemoExcludedOptionalModules.Contains(moduleId, StringComparer.OrdinalIgnoreCase))
            {
                config.EnabledModules.Add(moduleId);
            }
        }
    }

    /// <summary>
    /// Opens the configured database and enables the <c>DemoModeEnabled</c> system setting.
    /// Returns <see langword="null"/> on success or an error message on failure.
    /// </summary>
    internal static async Task<string?> EnableDemoModeSettingAsync(CliConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.ConnectionString))
        {
            return "No database connection string configured.";
        }

        if (!TryGetConfiguredProvider(config, out var databaseProvider))
        {
            return "No valid database provider configured.";
        }

        await using var provider = ServiceProviderFactory.CreateFromConnectionString(
            config.ConnectionString, databaseProvider);
        if (provider is null)
        {
            return "Could not connect to the database.";
        }

        try
        {
            using var scope = provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
            return await TryEnableDemoModeAsync(db);
        }
        catch (Exception ex)
        {
            return $"Could not enable Demo Mode: {ex.Message}";
        }
    }

    /// <summary>
    /// Writes <c>DemoModeEnabled = true</c> to a database context. Returns <see langword="null"/> on
    /// success or an error message when the change is rejected.
    /// </summary>
    internal static async Task<string?> TryEnableDemoModeAsync(CoreDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);

        var closedSetting = await db.SystemSettings
            .FirstOrDefaultAsync(setting =>
                setting.Module == SystemSettingKeys.CoreModule &&
                setting.Key == SystemSettingKeys.ClosedSystemEnabled);
        if (string.Equals(closedSetting?.Value, "true", StringComparison.OrdinalIgnoreCase))
        {
            return "Demo Mode cannot be enabled while Closed System mode is active.";
        }

        var demoSetting = await db.SystemSettings
            .FirstOrDefaultAsync(setting =>
                setting.Module == SystemSettingKeys.CoreModule &&
                setting.Key == SystemSettingKeys.DemoModeEnabled);
        if (demoSetting is null)
        {
            db.SystemSettings.Add(new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.DemoModeEnabled,
                Value = "true",
                Description = "When true, self-registered accounts become trial accounts (10 MB, no email, auto-delete after 5 days)"
            });
        }
        else
        {
            demoSetting.Value = "true";
            demoSetting.UpdatedAt = DateTime.UtcNow;
        }

        await db.SaveChangesAsync();
        return null;
    }

    /// <summary>
    /// Applies the operator's module selection to the <c>InstalledModules</c> registry: selected
    /// modules are added or enabled. Unselected modules are left untouched.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The selection is additive on purpose: it records what the operator asked to enable, never
    /// what they asked to disable. An administrator can enable or disable an optional module from
    /// the admin UI (or <c>dotnetcloud module start|stop</c>), and that decision must survive the
    /// selection sync that <c>dotnetcloud migrate</c> / the deploy script runs — otherwise every
    /// deploy silently disables modules enabled after setup. Modules not in the selection start out
    /// <see cref="ModuleInstallStatus.Disabled"/> only when they are first discovered
    /// (<c>ModuleRegistryReconciler</c>), never by flipping an existing row back.
    /// </para>
    /// <para>
    /// <see cref="CoreDbContext"/> is configured with <c>NoTracking</c> by default, so the rows must be
    /// loaded with <c>AsTracking()</c> — a detached read silently drops every status change on
    /// <c>SaveChanges</c>.
    /// </para>
    /// </remarks>
    /// <param name="db">The core database context.</param>
    /// <param name="enabledModules">The configured module ids.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of registry rows added or changed.</returns>
    internal static async Task<int> ApplyModuleSelectionToRegistryAsync(
        CoreDbContext db,
        IEnumerable<string> enabledModules,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(enabledModules);

        var selectedModules = enabledModules
            .Where(moduleId => !string.IsNullOrWhiteSpace(moduleId))
            .Select(moduleId => moduleId.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var installedModules = await db.InstalledModules
            .AsTracking()
            .ToListAsync(cancellationToken);
        var installedById = installedModules.ToDictionary(m => m.ModuleId, StringComparer.OrdinalIgnoreCase);
        var changes = 0;

        foreach (var moduleId in selectedModules)
        {
            if (!installedById.TryGetValue(moduleId, out var installed))
            {
                db.InstalledModules.Add(new DotNetCloud.Core.Data.Entities.Modules.InstalledModule
                {
                    ModuleId = moduleId,
                    Version = "1.0.0",
                    Status = ModuleInstallStatus.Enabled,
                    InstalledAt = DateTime.UtcNow,
                    IsRequired = RequiredModules.IsRequired(moduleId),
                });
                changes++;
                continue;
            }

            if (!string.Equals(installed.Status, ModuleInstallStatus.Enabled, StringComparison.OrdinalIgnoreCase))
            {
                installed.Status = ModuleInstallStatus.Enabled;
                changes++;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return changes;
    }

    private static async Task SyncEnabledModulesToDatabaseAsync(CliConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.ConnectionString))
        {
            return;
        }

        try
        {
            if (!TryGetConfiguredProvider(config, out var databaseProvider))
            {
                ConsoleOutput.WriteWarning("Could not resolve configured database provider. Skipping module sync.");
                return;
            }

            await using var provider = ServiceProviderFactory.CreateFromConnectionString(config.ConnectionString, databaseProvider);
            if (provider is null)
            {
                return;
            }

            using var scope = provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

            await ApplyModuleSelectionToRegistryAsync(db, config.EnabledModules);

            ConsoleOutput.WriteSuccess("Module selections synced to module registry.");
        }
        catch (Exception ex)
        {
            ConsoleOutput.WriteWarning($"Could not sync selected modules to the module registry: {ex.Message}");
            ConsoleOutput.WriteInfo("You can sync manually with: dotnetcloud module install <module-id>");
        }
    }

    /// <summary>
    /// Walks the user through individual database connection fields.
    /// </summary>
    private static string BuildConnectionStringGuided(string provider, out string? dbPassword)
    {
        dbPassword = null;

        switch (provider)
        {
            case "PostgreSQL":
            {
                var host = ConsoleOutput.Prompt("Database host", "localhost");
                var database = ConsoleOutput.Prompt("Database name", "dotnetcloud");
                var username = ConsoleOutput.Prompt("Database username", "dotnetcloud");

                Console.WriteLine();
                ConsoleOutput.WriteInfo("Choose a password for the database user.");
                ConsoleOutput.WriteInfo("Write it down — you'll need it if you ever reconfigure DotNetCloud.");

                while (true)
                {
                    var password = ConsoleOutput.PromptPassword("Database password");
                    var error = PasswordValidator.Validate(password);
                    if (error is not null)
                    {
                        ConsoleOutput.WriteError(error);
                        continue;
                    }

                    var confirm = ConsoleOutput.PromptPassword("Confirm database password");
                    if (password != confirm)
                    {
                        ConsoleOutput.WriteError("Passwords do not match. Please try again.");
                        continue;
                    }

                    dbPassword = password;
                    break;
                }

                Console.WriteLine();
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine("  ╔═══════════════════════════════════════════════════════════╗");
                Console.WriteLine("  ║  IMPORTANT: Write down your database credentials!        ║");
                Console.WriteLine($"  ║  Username: {username,-46}║");
                Console.WriteLine("  ║  Password: (the password you just entered)               ║");
                Console.WriteLine("  ║                                                          ║");
                Console.WriteLine("  ║  These are NOT the same as your DotNetCloud login.       ║");
                Console.WriteLine("  ║  You will choose your DotNetCloud login next.            ║");
                Console.WriteLine("  ╚═══════════════════════════════════════════════════════════╝");
                Console.ResetColor();
                Console.WriteLine();

                return DatabaseSetupHelper.BuildPostgreSqlConnectionString(
                    host, database, username, dbPassword);
            }

            case "SqlServer":
            {
                var server = ConsoleOutput.Prompt("Server address", "localhost");
                var database = ConsoleOutput.Prompt("Database name", "dotnetcloud");

                // Trusted_Connection (Windows/AD authentication) only works on
                // domain-joined Windows hosts. Default to SQL authentication
                // (password) so the wizard works on a stock Linux server too.
                var trusted = ConsoleOutput.PromptConfirm(
                    "Use Windows Authentication (Trusted Connection)?", defaultValue: false);

                if (trusted)
                {
                    return DatabaseSetupHelper.BuildSqlServerConnectionString(
                        server, database, null, null, trustedConnection: true);
                }

                var username = ConsoleOutput.Prompt("Database username", "dotnetcloud");

                while (true)
                {
                    var password = ConsoleOutput.PromptPassword("Database password");
                    var error = PasswordValidator.Validate(password);
                    if (error is not null)
                    {
                        ConsoleOutput.WriteError(error);
                        continue;
                    }

                    var confirm = ConsoleOutput.PromptPassword("Confirm database password");
                    if (password != confirm)
                    {
                        ConsoleOutput.WriteError("Passwords do not match. Please try again.");
                        continue;
                    }

                    dbPassword = password;
                    break;
                }

                return DatabaseSetupHelper.BuildSqlServerConnectionString(
                    server, database, username, dbPassword, trustedConnection: false);
            }

            default:
                return string.Empty;
        }
    }

    /// <summary>
    /// Parses a semicolon-delimited connection string into key-value pairs.
    /// </summary>
    private static Dictionary<string, string> ParseConnectionString(string connectionString)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var kvp = part.Split('=', 2);
            if (kvp.Length == 2)
            {
                result[kvp[0].Trim()] = kvp[1].Trim();
            }
        }

        return result;
    }

    /// <summary>
    /// Polls the health endpoint until it responds or the timeout elapses.
    /// </summary>
    private static async Task<bool> WaitForHealthAsync(CliConfig config, int timeoutSeconds)
    {
        using var handler = new HttpClientHandler();
        handler.ServerCertificateCustomValidationCallback = static (_, _, _, _) => true;

        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        var healthUrls = GetLocalHealthProbeUrls(config);

        while (DateTime.UtcNow < deadline)
        {
            foreach (var healthUrl in healthUrls)
            {
                try
                {
                    var response = await http.GetAsync(healthUrl);
                    if (response.IsSuccessStatusCode)
                    {
                        return true;
                    }
                }
                catch
                {
                    // Server not ready on this endpoint yet.
                }
            }

            await Task.Delay(TimeSpan.FromSeconds(2));
        }

        return false;
    }

    private static List<string> GetLocalHealthProbeUrls(CliConfig config)
    {
        var urls = new List<string>();

        if (config.EnableHttps)
        {
            urls.Add($"https://localhost:{config.HttpsPort}/health");
        }

        urls.Add($"http://localhost:{config.HttpPort}/health");

        return urls;
    }

    internal static async Task<bool> VerifyDatabaseConnectionAsync(CliConfig config)
    {
        try
        {
            if (!TryGetConfiguredProvider(config, out var databaseProvider))
            {
                return false;
            }

            await using var provider = ServiceProviderFactory.CreateFromConnectionString(config.ConnectionString, databaseProvider);
            if (provider is null)
            {
                return false;
            }

            // The provider factory above only registers DbContexts — it does NOT
            // open a connection. Probe connectivity for real so a missing role or
            // database is detected here (letting the auto-create path below run)
            // instead of reporting a false positive that later crash-loops the
            // server on first start with 28P01/3D000.
            using var scope = provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DotNetCloud.Core.Data.Context.CoreDbContext>();
            return await db.Database.CanConnectAsync();
        }
        catch
        {
            return false;
        }
    }

    private static bool TryGetConfiguredProvider(CliConfig config, out DatabaseProvider provider)
    {
        provider = default;

        return CliConfiguration.TryResolveDatabaseProvider(config.Database.Provider, out provider) ||
            CliConfiguration.TryResolveDatabaseProvider(config.DatabaseProvider, out provider);
    }

    internal static string MaskConnectionString(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return "(not set)";
        }

        // Mask password values in connection strings
        var parts = connectionString.Split(';');
        for (var i = 0; i < parts.Length; i++)
        {
            var kvp = parts[i].Split('=', 2);
            if (kvp.Length == 2)
            {
                var key = kvp[0].Trim().ToUpperInvariant();
                if (key is "PASSWORD" or "PWD")
                {
                    parts[i] = $"{kvp[0]}=****";
                }
            }
        }

        return string.Join(';', parts);
    }

    private static void WriteDemoCompletionSummary(CliConfig config, string loginUrl, bool serviceStarted)
    {
        ConsoleOutput.WriteHeader("Demo Install Summary");
        ConsoleOutput.WriteInfo("DotNetCloud used these settings for the demo install:");
        ConsoleOutput.WriteDetail("Database", "Local PostgreSQL on this machine");
        ConsoleOutput.WriteDetail("Public URL", $"https://{config.LetsEncryptDomain} (after reverse proxy setup)");
        ConsoleOutput.WriteDetail("Internal HTTPS URL", loginUrl);
        ConsoleOutput.WriteDetail("Trusted Reverse Proxy", string.Join(", ", config.ReverseProxy.KnownProxies));
        ConsoleOutput.WriteDetail("Certificate", $"Self-signed for {config.SelfSignedTlsHost} (trust the root CA on the reverse proxy)");
        ConsoleOutput.WriteDetail("Demo Mode", "Enabled");
        ConsoleOutput.WriteDetail("Modules", string.Join(", ", config.EnabledModules));
        ConsoleOutput.WriteDetail("Data Directory", config.DataDirectory);
        ConsoleOutput.WriteDetail("Log Directory", config.LogDirectory);
        ConsoleOutput.WriteDetail("Backup Directory", config.BackupDirectory);
        Console.WriteLine();

        ConsoleOutput.WriteInfo("What you need to know:");
        Console.WriteLine($"    1. DotNetCloud is running at {loginUrl} (self-signed certificate).");
        Console.WriteLine($"    2. Configure the external reverse proxy for https://{config.LetsEncryptDomain} to forward to {loginUrl}.");
        Console.WriteLine($"       The reverse proxy must be on the trusted proxy list: {string.Join(", ", config.ReverseProxy.KnownProxies)}.");
        Console.WriteLine("       Trust the DotNetCloud root CA on the reverse proxy (download at http://<internal-host>:<http-port>/root-ca.crt).");
        Console.WriteLine($"    3. After the reverse proxy is ready, open https://{config.LetsEncryptDomain} and sign in with {config.AdminUsername}.");
        Console.WriteLine("    4. Demo Mode is enabled: self-registered accounts are trial accounts with a 10 MB quota and 5-day lifetime.");
        Console.WriteLine(serviceStarted
            ? "    5. The DotNetCloud service is already running."
            : "    5. The service did not confirm as healthy yet. Check: sudo systemctl status dotnetcloud");
        Console.WriteLine("    6. Document editing (Collabora CODE) is installed automatically by the demo installer.");
        Console.WriteLine();
    }

    private static void WriteBeginnerCompletionSummary(CliConfig config, string loginUrl, bool serviceStarted)
    {
        ConsoleOutput.WriteHeader("Beginner Install Summary");
        ConsoleOutput.WriteInfo("DotNetCloud used these settings for your first install:");
        ConsoleOutput.WriteDetail("Database", "Local PostgreSQL on this machine");
        ConsoleOutput.WriteDetail("Database Name", DefaultPostgreSqlDatabase);
        ConsoleOutput.WriteDetail("Database User", DefaultPostgreSqlUser);
        ConsoleOutput.WriteDetail("Install Type", GetBeginnerInstallType(config));
        ConsoleOutput.WriteDetail("HTTPS", config.EnableHttps ? $"Enabled on port {config.HttpsPort}" : "Handled by your reverse proxy");
        ConsoleOutput.WriteDetail("Certificate", config.UseSelfSignedTls
            ? $"Self-signed for {config.SelfSignedTlsHost}"
            : IsBeginnerPublicReverseProxyMode(config) ? "Managed by your reverse proxy" : config.UseLetsEncrypt ? "Let's Encrypt" : "Existing certificate");
        ConsoleOutput.WriteDetail("Login URL", IsBeginnerPublicReverseProxyMode(config)
            ? $"https://{config.LetsEncryptDomain} (after reverse proxy setup)"
            : loginUrl);
        if (IsBeginnerPublicReverseProxyMode(config))
        {
            ConsoleOutput.WriteDetail("Internal App URL", loginUrl);
        }
        ConsoleOutput.WriteDetail("Required Modules", string.Join(", ", config.EnabledModules));
        ConsoleOutput.WriteDetail("Document Editing", "Skipped for the first install");
        ConsoleOutput.WriteDetail("Data Directory", config.DataDirectory);
        ConsoleOutput.WriteDetail("Log Directory", config.LogDirectory);
        ConsoleOutput.WriteDetail("Backup Directory", config.BackupDirectory);
        Console.WriteLine();

        ConsoleOutput.WriteInfo("What you need to know:");
        if (IsBeginnerPublicReverseProxyMode(config))
        {
            Console.WriteLine($"    1. DotNetCloud is running locally at {loginUrl}.");
            Console.WriteLine($"    2. Set up your reverse proxy to forward https://{config.LetsEncryptDomain} to http://localhost:{config.HttpPort}.");
            Console.WriteLine($"    3. Add TLS for {config.LetsEncryptDomain} on the reverse proxy.");
            Console.WriteLine($"    4. After that is done, open https://{config.LetsEncryptDomain} and sign in with {config.AdminUsername}.");
            Console.WriteLine("    5. If you want to test locally before the reverse proxy is ready, use the internal app URL shown above.");
            Console.WriteLine("       A reverse proxy is recommended for public installs because it keeps DotNetCloud on a local-only port and makes TLS/443 handling easier.");
            Console.WriteLine($"       Beginner guide: {ReverseProxyBeginnerGuideUrl}");
        }
        else if (IsBeginnerPublicDirectMode(config))
        {
            Console.WriteLine($"    1. DotNetCloud is configured to serve your public domain directly at {loginUrl}.");
            Console.WriteLine($"    2. Make sure your TLS certificate file exists at {config.TlsCertificatePath}.");
            Console.WriteLine($"    3. Make sure your firewall/router sends public traffic for {config.LetsEncryptDomain} to port {config.HttpsPort} on this server.");
            Console.WriteLine($"    4. Open {loginUrl} and sign in with {config.AdminUsername}.");
            Console.WriteLine("    5. A reverse proxy is still recommended for most public installs because it makes ports 80/443, certificate renewal, and future services easier to manage.");
            Console.WriteLine($"       If you want to switch to a reverse proxy later, use this guide: {ReverseProxyBeginnerGuideUrl}");
        }
        else
        {
            Console.WriteLine($"    1. Open {loginUrl} in your browser.");
            Console.WriteLine($"    2. Sign in with {config.AdminUsername} and the admin password you chose.");
            if (config.UseSelfSignedTls)
            {
                Console.WriteLine("    3. Your browser will likely show a certificate warning the first time because this install uses a self-signed certificate.");
                Console.WriteLine("       That is expected on a private/home server install.");
            }
            else
            {
                Console.WriteLine("    3. HTTPS is enabled and ready to use.");
            }
        }

        if (serviceStarted)
        {
            Console.WriteLine((IsBeginnerPublicReverseProxyMode(config) || IsBeginnerPublicDirectMode(config))
                ? "    6. The DotNetCloud service is already running."
                : "    4. The DotNetCloud service is already running.");
        }
        else
        {
            Console.WriteLine((IsBeginnerPublicReverseProxyMode(config) || IsBeginnerPublicDirectMode(config))
                ? "    6. The service did not confirm as healthy yet. Re-run: sudo dotnetcloud setup --beginner"
                : "    4. The service did not confirm as healthy yet. Re-run: sudo dotnetcloud setup --beginner");
        }

        Console.WriteLine((IsBeginnerPublicReverseProxyMode(config) || IsBeginnerPublicDirectMode(config))
            ? "    7. Later, if you want more features, you can run setup again or install document editing with: sudo dotnetcloud collabora-install"
            : "    5. Later, if you want more features, you can run setup again or install document editing with: sudo dotnetcloud collabora-install");
        Console.WriteLine();
    }

    private static int GetDefaultBeginnerDeploymentChoice(CliConfig config)
    {
        if (IsBeginnerPublicDirectMode(config))
        {
            return 2;
        }

        return IsBeginnerPublicReverseProxyMode(config) ? 1 : 0;
    }

    private static bool IsBeginnerPublicReverseProxyMode(CliConfig config)
    {
        return !config.EnableHttps
            && !string.IsNullOrWhiteSpace(config.LetsEncryptDomain)
            && !config.UseSelfSignedTls;
    }

    private static bool IsBeginnerPublicDirectMode(CliConfig config)
    {
        return config.EnableHttps
            && !config.UseSelfSignedTls
            && !string.IsNullOrWhiteSpace(config.LetsEncryptDomain)
            && HasExistingCertificate(config);
    }

    /// <summary>
    /// Returns <c>true</c> when a previously-configured TLS certificate file
    /// actually exists on disk. Used to decide whether "use existing
    /// certificate" should be offered as the default TLS mode.
    /// </summary>
    internal static bool HasExistingCertificate(CliConfig config)
    {
        return !string.IsNullOrWhiteSpace(config.TlsCertificatePath)
            && File.Exists(config.TlsCertificatePath);
    }

    private static string GetBeginnerInstallType(CliConfig config)
    {
        if (IsBeginnerPublicReverseProxyMode(config))
        {
            return "Public domain behind a reverse proxy";
        }

        if (IsBeginnerPublicDirectMode(config))
        {
            return "Public domain served directly by DotNetCloud";
        }

        return "Private home/LAN or local test install";
    }

    private static string GetOrCreateBeginnerDatabasePassword(string? existingConnectionString)
    {
        var parts = ParseConnectionString(existingConnectionString ?? string.Empty);
        var existingPassword = parts.GetValueOrDefault("password")
            ?? parts.GetValueOrDefault("pwd");

        if (!string.IsNullOrWhiteSpace(existingPassword))
        {
            return existingPassword;
        }

        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))
            .Replace('+', 'A')
            .Replace('/', 'b');
    }

    private static string GetDefaultBeginnerTlsHost(CliConfig config)
    {
        if (!string.IsNullOrWhiteSpace(config.SelfSignedTlsHost))
        {
            return config.SelfSignedTlsHost;
        }

        try
        {
            var hostName = System.Net.Dns.GetHostName();
            var fqdn = System.Net.Dns.GetHostEntry(hostName).HostName;
            if (!string.IsNullOrWhiteSpace(fqdn))
            {
                return fqdn;
            }
        }
        catch
        {
            // Fall back to the local machine name below.
        }

        return Environment.MachineName;
    }

    private static string GetDefaultSelfSignedCertificatePath(CliConfig config, string? currentPath)
    {
        var certDir = CliConfiguration.IsSystemInstall
            ? Path.Combine(CliConfiguration.GetConfigDirectory(), "certs")
            : Path.Combine(config.DataDirectory, "certs");

        var shouldNormalizePath = string.IsNullOrWhiteSpace(currentPath)
            || !Path.IsPathRooted(currentPath)
            || string.Equals(
                Path.GetFileName(currentPath),
                "dotnetcloud-localhost.pfx",
                StringComparison.OrdinalIgnoreCase);

        return shouldNormalizePath
            ? Path.Combine(certDir, "dotnetcloud-selfsigned.pfx")
            : currentPath!;
    }

    private static string BuildLoginUrl(CliConfig config)
    {
        // If Let's Encrypt is configured, the user has a real domain.
        if (config.EnableHttps && config.UseLetsEncrypt
            && !string.IsNullOrWhiteSpace(config.LetsEncryptDomain))
        {
            // Port 443 is the default for HTTPS — omit it from the URL.
            return config.HttpsPort == 443
                ? $"https://{config.LetsEncryptDomain}"
                : $"https://{config.LetsEncryptDomain}:{config.HttpsPort}";
        }

        if (config.EnableHttps && config.UseSelfSignedTls
            && !string.IsNullOrWhiteSpace(config.SelfSignedTlsHost))
        {
            return $"https://{config.SelfSignedTlsHost}:{config.HttpsPort}";
        }

        if (config.EnableHttps)
        {
            return $"https://localhost:{config.HttpsPort}";
        }

        return $"http://localhost:{config.HttpPort}";
    }

    private static async Task<bool> ProvisionLetsEncryptCertificateAsync(CliConfig config)
    {
        var domain = config.LetsEncryptDomain;
        if (string.IsNullOrWhiteSpace(domain))
        {
            ConsoleOutput.WriteError("Let's Encrypt is enabled but no domain is configured.");
            return false;
        }

        var adminEmail = config.AdminEmail;
        if (string.IsNullOrWhiteSpace(adminEmail))
        {
            adminEmail = $"admin@{domain}";
        }

        // Ensure certbot is installed for issuance and automatic renewal. On
        // Linux this installs certbot via apt-get when missing; on Windows it is
        // a no-op (certbot dropped Windows support), so the built-in ACME client
        // is used there. A failure here does not block provisioning.
        CertbotInstaller.EnsureInstalled();

        // Check DNS resolution first
        ConsoleOutput.WriteInfo($"Checking DNS for {domain}...");
        if (!AcmeService.CanDomainResolveToLocalMachine(domain))
        {
            ConsoleOutput.WriteWarning($"Domain '{domain}' does not appear to resolve to this server.");
            ConsoleOutput.WriteInfo("Ensure DNS A/AAAA record points to this machine's public IP before continuing.");
            if (!ConsoleOutput.PromptConfirm("Continue anyway?", defaultValue: false))
            {
                return false;
            }
        }

        // Check port 80 availability
        if (!AcmeService.IsPort80Available())
        {
            ConsoleOutput.WriteWarning("Port 80 is not available. Let's Encrypt HTTP-01 validation requires port 80.");
            ConsoleOutput.WriteInfo("Ensure no other service is using port 80 and try again.");
            return false;
        }

        ConsoleOutput.WriteInfo($"Provisioning Let's Encrypt certificate for {domain}...");

        // Determine the target cert path before provisioning so the service
        // knows where to look when it starts.
        config.TlsCertificatePath = AcmeService.GetCertificatePath(config, domain);

        var success = await AcmeService.ProvisionCertificateAsync(
            domain,
            adminEmail,
            config);

        if (success)
        {
            ConsoleOutput.WriteSuccess($"Let's Encrypt certificate for {domain} is ready.");
            ConsoleOutput.WriteInfo($"Certificate path: {config.TlsCertificatePath}");
        }
        else
        {
            ConsoleOutput.WriteError("Let's Encrypt certificate provisioning failed.");
            ConsoleOutput.WriteInfo("You can re-run setup and choose a different TLS mode:");
            ConsoleOutput.WriteInfo("  - Option 2: Self-signed (private testing)");
            ConsoleOutput.WriteInfo("  - Option 3: Use an existing certificate file");
        }

        return success;
    }

    private static async Task<bool> EnsureTlsCertificateIfNeeded(CliConfig config)
    {
        if (!config.EnableHttps)
        {
            return true;
        }

        // Handle Let's Encrypt / ACME provisioning
        if (config.UseLetsEncrypt)
        {
            return await ProvisionLetsEncryptCertificateAsync(config);
        }

        if (!config.UseSelfSignedTls)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(config.TlsCertificatePath))
        {
            ConsoleOutput.WriteError("Self-signed TLS mode selected, but certificate path is empty.");
            return false;
        }

        try
        {
            var certPath = config.TlsCertificatePath;
            var certDir = Path.GetDirectoryName(certPath);
            if (!string.IsNullOrWhiteSpace(certDir))
            {
                Directory.CreateDirectory(certDir);
            }

            if (File.Exists(certPath))
            {
                if (!EnsureCertificateFilePermissions(certPath))
                {
                    return false;
                }

                ConsoleOutput.WriteSuccess($"Using existing self-signed TLS certificate: {certPath}");
                return true;
            }

            var host = string.IsNullOrWhiteSpace(config.SelfSignedTlsHost)
                ? "localhost"
                : config.SelfSignedTlsHost.Trim();

            // Generate a root CA (the trust anchor users install) and a leaf
            // server certificate signed by it. A single self-signed leaf cannot
            // be installed as a trusted root on Windows/Firefox/NSS; a proper
            // root + leaf chain is required.
            using var rootRsa = RSA.Create(2048);
            var rootRequest = new CertificateRequest(
                "CN=DotNetCloud Local Root CA",
                rootRsa,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);
            rootRequest.CertificateExtensions.Add(
                new X509BasicConstraintsExtension(true, false, 0, true));
            rootRequest.CertificateExtensions.Add(
                new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
            rootRequest.CertificateExtensions.Add(
                new X509SubjectKeyIdentifierExtension(rootRequest.PublicKey, false));

            using var rootCert = rootRequest.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddMinutes(-5),
                DateTimeOffset.UtcNow.AddYears(10));

            using var leafRsa = RSA.Create(2048);
            var leafRequest = new CertificateRequest(
                $"CN={host}",
                leafRsa,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);
            leafRequest.CertificateExtensions.Add(
                new X509BasicConstraintsExtension(false, false, 0, true));
            leafRequest.CertificateExtensions.Add(
                new X509KeyUsageExtension(
                    X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
                    false));
            leafRequest.CertificateExtensions.Add(
                new X509EnhancedKeyUsageExtension(
                    new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") },
                    false));
            leafRequest.CertificateExtensions.Add(
                new X509SubjectKeyIdentifierExtension(leafRequest.PublicKey, false));

            var sanBuilder = new SubjectAlternativeNameBuilder();
            sanBuilder.AddDnsName(host);
            sanBuilder.AddDnsName("localhost");
            sanBuilder.AddIpAddress(System.Net.IPAddress.Loopback);
            sanBuilder.AddIpAddress(System.Net.IPAddress.IPv6Loopback);
            leafRequest.CertificateExtensions.Add(sanBuilder.Build());

            using var leafCert = leafRequest.Create(
                rootCert,
                DateTimeOffset.UtcNow.AddMinutes(-5),
                DateTimeOffset.UtcNow.AddYears(2),
                RandomNumberGenerator.GetBytes(16));

            using var leafWithKey = leafCert.CopyWithPrivateKey(leafRsa);
            var pfxBytes = new X509Certificate2Collection(new[] { leafWithKey, rootCert })
                .Export(X509ContentType.Pfx, string.Empty)!;
            File.WriteAllBytes(certPath, pfxBytes);

            if (!EnsureCertificateFilePermissions(certPath))
            {
                return false;
            }

            // PEM bundle (leaf key + leaf cert + root cert) for Collabora/coolwsd.
            var pemPath = Path.ChangeExtension(certPath, ".pem");
            var pemContent = leafRsa.ExportRSAPrivateKeyPem()
                + leafCert.ExportCertificatePem()
                + rootCert.ExportCertificatePem();
            File.WriteAllText(pemPath, pemContent);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(pemPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
                TryRunCommand("chown", "root:dotnetcloud", pemPath);
            }

            // Export the root CA alone so it can be installed as a trust anchor.
            var rootCaPath = Path.Combine(
                string.IsNullOrWhiteSpace(certDir) ? "." : certDir,
                "dotnetcloud-root-ca.crt");
            File.WriteAllText(rootCaPath, rootCert.ExportCertificatePem());
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(rootCaPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
                TryRunCommand("chown", "root:dotnetcloud", rootCaPath);
            }

            // Trust the root CA on the server itself so its own processes (module
            // gRPC clients, module hosts, Blazor Server loopback HTTP calls) can
            // validate the self-signed certificate. Without this, module loading
            // fails with "The SSL connection could not be established".
            InstallRootCaIntoSystemTrustStore(rootCaPath);

            ConsoleOutput.WriteSuccess($"Generated self-signed TLS certificate: {certPath}");
            ConsoleOutput.WriteInfo($"Root CA exported to {rootCaPath}.");
            ConsoleOutput.WriteInfo("To trust this server from another device, download the root CA at:");
            ConsoleOutput.WriteInfo($"  http://{config.SelfSignedTlsHost ?? "localhost"}:{config.HttpPort}/root-ca.crt");
            return true;
        }
        catch (Exception ex)
        {
            ConsoleOutput.WriteError($"Failed to generate self-signed TLS certificate: {ex.Message}");
            ConsoleOutput.WriteInfo("You can switch to an existing certificate path or rerun setup.");
            return false;
        }
    }

    /// <summary>
    /// Installs the generated root CA into the Linux system trust store so the
    /// server's own processes (module gRPC clients, module hosts, Blazor Server
    /// loopback calls) can validate the self-signed certificate. Also removes
    /// stale DotNetCloud certs from previous installs (same subject name, but a
    /// different key) so chain validation doesn't pick the wrong issuer.
    /// Best-effort — a failure here does not block setup.
    /// </summary>
    private static void InstallRootCaIntoSystemTrustStore(string rootCaPath)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        try
        {
            const string caDir = "/usr/local/share/ca-certificates";
            const string targetPath = caDir + "/dotnetcloud-root-ca.crt";

            var targetFullPath = Path.GetFullPath(targetPath);
            foreach (var stale in Directory.EnumerateFiles(caDir, "dotnetcloud*.crt"))
            {
                if (!string.Equals(Path.GetFullPath(stale), targetFullPath, StringComparison.Ordinal))
                {
                    File.Delete(stale);
                }
            }

            File.Copy(rootCaPath, targetPath, overwrite: true);
            File.SetUnixFileMode(targetPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

            var psi = new ProcessStartInfo("update-ca-certificates")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var process = Process.Start(psi);
            process?.WaitForExit();
        }
        catch
        {
            ConsoleOutput.WriteWarning("Could not install the root CA into the system trust store.");
        }
    }

    private static bool EnsureCertificateFilePermissions(string certPath)
    {
        if (OperatingSystem.IsWindows())
        {
            return true;
        }

        try
        {
            // Linux system installs run the service as dotnetcloud:dotnetcloud.
            // Keep cert private while still readable by the service user via group read.
            if (CliConfiguration.IsSystemInstall)
            {
                var ownerUpdated = TryRunCommand("chown", "root:dotnetcloud", certPath);
                if (!ownerUpdated)
                {
                    ConsoleOutput.WriteError("Failed to set TLS certificate ownership to root:dotnetcloud.");
                    ConsoleOutput.WriteInfo("Ensure cert file is readable by the dotnetcloud service user.");
                    return false;
                }

                File.SetUnixFileMode(certPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
            }
            else
            {
                File.SetUnixFileMode(certPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            return true;
        }
        catch (Exception ex)
        {
            ConsoleOutput.WriteError($"Failed to set TLS certificate permissions: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Generates a cryptographically random WOPI token signing key (base64).
    /// </summary>
    internal static string GenerateWopiTokenSigningKey()
    {
        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    }

    /// <summary>
    /// Ensures <c>config.json</c> is readable by the dotnetcloud service user on
    /// system installs. Setup runs as root, so without this the file would be
    /// root-only and the service could not load its configuration.
    /// </summary>
    private static void EnsureConfigFilePermissions()
    {
        if (!CliConfiguration.IsSystemInstall || OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var configPath = CliConfiguration.GetConfigFilePath();
            TryRunCommand("chown", "root:dotnetcloud", configPath);
            File.SetUnixFileMode(configPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        }
        catch (Exception ex)
        {
            ConsoleOutput.WriteWarning($"Could not set config.json permissions: {ex.Message}");
        }
    }

    private static bool TryRunCommand(string fileName, params string[] arguments)
    {
        try
        {
            using var process = new Process
            {
                StartInfo =
                {
                    FileName = fileName,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };

            foreach (var argument in arguments)
            {
                process.StartInfo.ArgumentList.Add(argument);
            }

            process.Start();
            process.WaitForExit();
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Prompts the user to enable TOTP MFA, with a <c>?</c> option that explains what TOTP is.
    /// Loops until the user answers Y or N.
    /// </summary>
    private static bool PromptTotpWithHelp()
    {
        while (true)
        {
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.Write("  Enable TOTP MFA for admin account? [Y/n/?]: ");
            Console.ResetColor();

            var input = Console.ReadLine()?.Trim().ToUpperInvariant();
            switch (input)
            {
                case "Y":
                case "YES":
                    return true;
                case "N":
                case "NO":
                    return false;
                case "?":
                    PrintTotpExplanation();
                    Console.WriteLine();
                    break;
                case "":
                    return true; // default
                default:
                    ConsoleOutput.WriteInfo("Please answer Y (yes), N (no), or ? for help.");
                    Console.WriteLine();
                    break;
            }
        }
    }

    /// <summary>
    /// Prints an explanation of TOTP so the user can make an informed decision.
    /// </summary>
    private static void PrintTotpExplanation()
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine();
        Console.WriteLine("  ── What is TOTP? ──────────────────────────────────────────────");
        Console.ResetColor();
        Console.WriteLine();
        Console.WriteLine("  TOTP (Time-based One-Time Password) is a multi-factor");
        Console.WriteLine("  authentication (MFA) method defined in RFC 6238.");
        Console.WriteLine();
        Console.WriteLine("  When enabled:");
        Console.WriteLine("    • The server generates a secret key and displays a QR code");
        Console.WriteLine("      during your first login.");
        Console.WriteLine("    • You scan that QR code with an authenticator app");
        Console.WriteLine("      (Google Authenticator, Authy, 1Password, Bitwarden, etc.).");
        Console.WriteLine("    • The app generates a new 6-digit code every 30 seconds");
        Console.WriteLine("      based on the shared secret and the current time.");
        Console.WriteLine("    • Every login requires BOTH your password AND the current");
        Console.WriteLine("      code from your authenticator app — a significant security");
        Console.WriteLine("      improvement over a password alone.");
        Console.WriteLine();
        Console.WriteLine("  Without TOTP, anyone who learns your password can log in.");
        Console.WriteLine("  With TOTP, they would also need physical access to your phone.");
        Console.WriteLine();
        Console.WriteLine("  ─────────────────────────────────────────────────────────────────");
        Console.WriteLine();
        Console.Write("  Press Enter to return to the prompt...");
        Console.ReadLine();
    }
}
