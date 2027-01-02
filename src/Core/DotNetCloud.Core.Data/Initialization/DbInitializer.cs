using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Constants;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Organizations;
using DotNetCloud.Core.Data.Entities.Permissions;
using DotNetCloud.Core.Data.Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Data.Initialization;

/// <summary>
/// Provides database initialization and seeding functionality for the DotNetCloud platform.
/// </summary>
/// <remarks>
/// DbInitializer is responsible for:
/// - Creating and migrating the database to the latest schema version
/// - Seeding default org role definitions (Org Admin, Org Manager, Org Member)
/// - Seeding default system settings with recommended configuration values
///
/// This class is typically invoked during the initial setup wizard (dotnetcloud setup)
/// or programmatically during application startup when the database is first created.
///
/// All seeding operations are idempotent - they check for existing data before insertion
/// to prevent duplicate entries and allow safe re-execution.
/// </remarks>
public class DbInitializer
{
    private readonly CoreDbContext _context;
    private readonly ILogger<DbInitializer> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="DbInitializer"/> class.
    /// </summary>
    /// <param name="context">The database context to initialize</param>
    /// <param name="logger">Logger for initialization operations</param>
    public DbInitializer(CoreDbContext context, ILogger<DbInitializer> logger)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Initializes the database with schema and default data.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for async operations</param>
    /// <remarks>
    /// This method performs the following operations in order:
    /// 1. Creates database and applies migrations
    /// 2. Seeds default org role definitions
    /// 3. Seeds default system settings
    /// 4. Seeds default organization
    /// 5. Seeds built-in groups
    ///
    /// All operations are wrapped in a transaction (for relational databases) to ensure atomicity.
    /// If any step fails, all changes are rolled back.
    /// </remarks>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            _logger.LogInformation("Starting database initialization...");

            // First ensure database exists and is migrated
            await EnsureDatabaseAsync(cancellationToken);

            // Seed default data (transaction only for relational databases)
            var isRelational = _context.Database.IsRelational();

            if (isRelational)
            {
                // Use the execution strategy to wrap the transaction
                var strategy = _context.Database.CreateExecutionStrategy();
                await strategy.ExecuteAsync(async () =>
                {
                    await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);

                    try
                    {
                        // Seed default data
                        await SeedDefaultRolesAsync(cancellationToken);
                        // Permissions seeding is deferred to a future phase.
                        // The permission entities and RolePermission junction exist as scaffolding
                        // but are not populated or enforced at runtime.
                        // await SeedDefaultPermissionsAsync(cancellationToken);
                        await SeedSystemSettingsAsync(cancellationToken);
                        await SeedDefaultOrganizationAsync(cancellationToken);
                        await SeedBuiltInGroupsAsync(cancellationToken);

                        // Commit transaction
                        await transaction.CommitAsync(cancellationToken);

                        _logger.LogInformation("Database initialization completed successfully.");
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error during database seeding. Rolling back transaction.");
                        await transaction.RollbackAsync(cancellationToken);
                        throw;
                    }
                });
            }
            else
            {
                // For in-memory databases, seed without transaction
                await SeedDefaultRolesAsync(cancellationToken);
                // Permissions seeding is deferred to a future phase.
                // await SeedDefaultPermissionsAsync(cancellationToken);
                await SeedSystemSettingsAsync(cancellationToken);
                await SeedDefaultOrganizationAsync(cancellationToken);
                await SeedBuiltInGroupsAsync(cancellationToken);

                _logger.LogInformation("Database initialization completed successfully (in-memory).");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Database initialization failed.");
            throw;
        }
    }

    /// <summary>
    /// Ensures the database exists and applies all pending migrations.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for async operations</param>
    private async Task EnsureDatabaseAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Ensuring database exists and is migrated to latest version...");

        // Check if the database provider supports migrations (i.e., not in-memory)
        var isRelational = _context.Database.IsRelational();

        if (isRelational)
        {
            // First, verify the database exists. MigrateAsync will try to CREATE DATABASE
            // if it doesn't exist, which requires elevated permissions that the runtime user
            // may not have. Check connectivity first to give a clear error message.
            var dbExists = await _context.Database.CanConnectAsync(cancellationToken);

            if (!dbExists)
            {
                _logger.LogInformation(
                    "Database does not exist — migrating will create it (requires CREATEDB / CREATE DATABASE).");

                try
                {
                    // MigrateAsync creates the database when it is missing and then applies the
                    // migration history. Do not call EnsureCreatedAsync first: it builds the schema
                    // without __EFMigrationsHistory, so the first migration then replays against
                    // existing tables and fails forever with "already exists".
                    await _context.Database.MigrateAsync(cancellationToken);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        "The database does not exist and could not be created. The configured user may "
                        + "lack CREATEDB / CREATE DATABASE permission. Create the database manually or run "
                        + $"'dotnetcloud setup'. Underlying error: {ex.Message}", ex);
                }

                _logger.LogInformation("Database created and migrations applied successfully.");
            }
            else
            {
                // Check if there are any pending migrations. This query needs a live connection, so
                // it runs only after the database is known to exist.
                var pendingMigrations = await _context.Database.GetPendingMigrationsAsync(cancellationToken);

                if (pendingMigrations.Any())
                {
                    _logger.LogInformation("Applying {Count} pending migrations...", pendingMigrations.Count());
                    await _context.Database.MigrateAsync(cancellationToken);
                    _logger.LogInformation("Migrations applied successfully.");
                }
                else
                {
                    _logger.LogInformation("Database is up to date. No pending migrations.");
                }
            }
        }
        else
        {
            // For in-memory databases, just ensure created
            await _context.Database.EnsureCreatedAsync(cancellationToken);
            _logger.LogInformation("In-memory database created.");
        }

        // Verify database can be accessed
        var canConnect = await _context.Database.CanConnectAsync(cancellationToken);
        if (!canConnect)
        {
            throw new InvalidOperationException("Cannot connect to database after migration.");
        }
    }

    /// <summary>
    /// Seeds default org role definitions into the database.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for async operations</param>
    /// <remarks>
    /// Creates the three organization-scoped roles using well-known GUIDs:
    /// - Org Admin: Full control over an organization including members, teams, and module data.
    /// - Org Manager: Can create and edit organization resources and manage teams.
    /// - Org Member: Default read-level access to view and consume organization resources.
    ///
    /// These roles are stored in the Permissions.Role table (distinct from AspNetRoles).
    /// The GUIDs are referenced by OrganizationMember.RoleIds at runtime.
    ///
    /// Uses upsert-by-ID: existing rows with matching well-known GUIDs are updated in place.
    /// Roles from the old seed set (Administrator/User/Guest/Moderator with random GUIDs)
    /// are kept but no longer qualify as well-known org roles.
    /// </remarks>
    private async Task SeedDefaultRolesAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Seeding default org roles...");

        var wellKnownIds = OrgRoleIds.All.ToHashSet();

        // Fetch any existing roles that overlap with well-known GUIDs
        var existingRoles = await _context.Roles
            .Where(r => wellKnownIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, cancellationToken);

        var newRoles = new List<Role>();
        var updatedCount = 0;

        var definitions = new[]
        {
            (Id: OrgRoleIds.OrgAdmin, Name: "Org Admin", Description: "Full control over an organization including members, teams, groups, and all module data."),
            (Id: OrgRoleIds.OrgManager, Name: "Org Manager", Description: "Can create and edit organization resources such as calendars, shared folders, and manage teams."),
            (Id: OrgRoleIds.OrgMember, Name: "Org Member", Description: "Can view and use organization resources. Default role for new members.")
        };

        foreach (var def in definitions)
        {
            if (existingRoles.TryGetValue(def.Id, out var existing))
            {
                if (existing.Name != def.Name || existing.Description != def.Description || !existing.IsSystemRole)
                {
                    existing.Name = def.Name;
                    existing.Description = def.Description;
                    existing.IsSystemRole = true;
                    updatedCount++;
                }
            }
            else
            {
                newRoles.Add(new Role
                {
                    Id = def.Id,
                    Name = def.Name,
                    Description = def.Description,
                    IsSystemRole = true
                });
            }
        }

        if (newRoles.Count > 0)
        {
            await _context.Roles.AddRangeAsync(newRoles, cancellationToken);
        }

        if (newRoles.Count > 0 || updatedCount > 0)
        {
            await _context.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Seeded {New} new org roles, updated {Updated} existing.", newRoles.Count, updatedCount);
        }
        else
        {
            _logger.LogInformation("All well-known org roles already present and up-to-date.");
        }
    }

    /// <summary>
    /// Seeds default permissions into the database.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for async operations</param>
    /// <remarks>
    /// Creates permissions for all core modules following a hierarchical naming convention.
    /// Permissions are organized by module and action type (e.g., "files.upload", "users.create").
    /// 
    /// Core modules include:
    /// - Core: System administration and user management
    /// - Files: File storage and sharing
    /// - Chat: Messaging and notifications
    /// - Calendar: Event and scheduling
    /// - Contacts: Contact management
    /// - Notes: Note-taking and documentation
    /// 
    /// This operation is idempotent - existing permissions are not duplicated.
    /// </remarks>
    private async Task SeedDefaultPermissionsAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Seeding default permissions...");

        // Check if permissions already exist
        var existingPermissionsCount = await _context.Permissions.CountAsync(cancellationToken);
        if (existingPermissionsCount > 0)
        {
            _logger.LogInformation("Permissions already exist. Skipping permission seeding.");
            return;
        }

        var defaultPermissions = new List<Permission>();

        // Core module permissions
        defaultPermissions.AddRange(new[]
        {
            new Permission { Id = Guid.CreateVersion7(), Code = "core.admin", DisplayName = "System Administration", Description = "Full administrative access to system configuration and settings." },
            new Permission { Id = Guid.CreateVersion7(), Code = "core.users.view", DisplayName = "View Users", Description = "View user accounts and profiles." },
            new Permission { Id = Guid.CreateVersion7(), Code = "core.users.create", DisplayName = "Create Users", Description = "Create new user accounts." },
            new Permission { Id = Guid.CreateVersion7(), Code = "core.users.edit", DisplayName = "Edit Users", Description = "Modify existing user accounts and profiles." },
            new Permission { Id = Guid.CreateVersion7(), Code = "core.users.delete", DisplayName = "Delete Users", Description = "Delete user accounts." },
            new Permission { Id = Guid.CreateVersion7(), Code = "core.roles.view", DisplayName = "View Roles", Description = "View role definitions and assignments." },
            new Permission { Id = Guid.CreateVersion7(), Code = "core.roles.create", DisplayName = "Create Roles", Description = "Create new custom roles." },
            new Permission { Id = Guid.CreateVersion7(), Code = "core.roles.edit", DisplayName = "Edit Roles", Description = "Modify existing custom roles." },
            new Permission { Id = Guid.CreateVersion7(), Code = "core.roles.delete", DisplayName = "Delete Roles", Description = "Delete custom roles." },
            new Permission { Id = Guid.CreateVersion7(), Code = "core.settings.view", DisplayName = "View Settings", Description = "View system and module settings." },
            new Permission { Id = Guid.CreateVersion7(), Code = "core.settings.edit", DisplayName = "Edit Settings", Description = "Modify system and module settings." },
            new Permission { Id = Guid.CreateVersion7(), Code = "core.modules.view", DisplayName = "View Modules", Description = "View installed modules and their status." },
            new Permission { Id = Guid.CreateVersion7(), Code = "core.modules.manage", DisplayName = "Manage Modules", Description = "Install, uninstall, start, and stop modules." }
        });

        // Files module permissions
        defaultPermissions.AddRange(new[]
        {
            new Permission { Id = Guid.CreateVersion7(), Code = "files.view", DisplayName = "View Files", Description = "View files and folders." },
            new Permission { Id = Guid.CreateVersion7(), Code = "files.upload", DisplayName = "Upload Files", Description = "Upload new files." },
            new Permission { Id = Guid.CreateVersion7(), Code = "files.download", DisplayName = "Download Files", Description = "Download files." },
            new Permission { Id = Guid.CreateVersion7(), Code = "files.edit", DisplayName = "Edit Files", Description = "Edit file content and metadata." },
            new Permission { Id = Guid.CreateVersion7(), Code = "files.delete", DisplayName = "Delete Files", Description = "Delete files and folders." },
            new Permission { Id = Guid.CreateVersion7(), Code = "files.share", DisplayName = "Share Files", Description = "Share files with other users or publicly." },
            new Permission { Id = Guid.CreateVersion7(), Code = "files.versions", DisplayName = "Manage File Versions", Description = "View and restore file versions." }
        });

        // Chat module permissions
        defaultPermissions.AddRange(new[]
        {
            new Permission { Id = Guid.CreateVersion7(), Code = "chat.send", DisplayName = "Send Messages", Description = "Send messages in channels and direct messages." },
            new Permission { Id = Guid.CreateVersion7(), Code = "chat.read", DisplayName = "Read Messages", Description = "Read messages in channels and direct messages." },
            new Permission { Id = Guid.CreateVersion7(), Code = "chat.channels.create", DisplayName = "Create Channels", Description = "Create new chat channels." },
            new Permission { Id = Guid.CreateVersion7(), Code = "chat.channels.edit", DisplayName = "Edit Channels", Description = "Modify channel settings and members." },
            new Permission { Id = Guid.CreateVersion7(), Code = "chat.channels.delete", DisplayName = "Delete Channels", Description = "Delete chat channels." },
            new Permission { Id = Guid.CreateVersion7(), Code = "chat.moderate", DisplayName = "Moderate Chat", Description = "Delete messages and manage channel behavior." }
        });

        // Calendar module permissions
        defaultPermissions.AddRange(new[]
        {
            new Permission { Id = Guid.CreateVersion7(), Code = "calendar.view", DisplayName = "View Calendar", Description = "View calendar events." },
            new Permission { Id = Guid.CreateVersion7(), Code = "calendar.create", DisplayName = "Create Events", Description = "Create new calendar events." },
            new Permission { Id = Guid.CreateVersion7(), Code = "calendar.edit", DisplayName = "Edit Events", Description = "Modify existing calendar events." },
            new Permission { Id = Guid.CreateVersion7(), Code = "calendar.delete", DisplayName = "Delete Events", Description = "Delete calendar events." },
            new Permission { Id = Guid.CreateVersion7(), Code = "calendar.share", DisplayName = "Share Calendar", Description = "Share calendar with other users." }
        });

        // Contacts module permissions
        defaultPermissions.AddRange(new[]
        {
            new Permission { Id = Guid.CreateVersion7(), Code = "contacts.view", DisplayName = "View Contacts", Description = "View contact information." },
            new Permission { Id = Guid.CreateVersion7(), Code = "contacts.create", DisplayName = "Create Contacts", Description = "Create new contacts." },
            new Permission { Id = Guid.CreateVersion7(), Code = "contacts.edit", DisplayName = "Edit Contacts", Description = "Modify existing contacts." },
            new Permission { Id = Guid.CreateVersion7(), Code = "contacts.delete", DisplayName = "Delete Contacts", Description = "Delete contacts." },
            new Permission { Id = Guid.CreateVersion7(), Code = "contacts.share", DisplayName = "Share Contacts", Description = "Share contacts with other users." }
        });

        // Notes module permissions
        defaultPermissions.AddRange(new[]
        {
            new Permission { Id = Guid.CreateVersion7(), Code = "notes.view", DisplayName = "View Notes", Description = "View notes and documents." },
            new Permission { Id = Guid.CreateVersion7(), Code = "notes.create", DisplayName = "Create Notes", Description = "Create new notes." },
            new Permission { Id = Guid.CreateVersion7(), Code = "notes.edit", DisplayName = "Edit Notes", Description = "Modify existing notes." },
            new Permission { Id = Guid.CreateVersion7(), Code = "notes.delete", DisplayName = "Delete Notes", Description = "Delete notes." },
            new Permission { Id = Guid.CreateVersion7(), Code = "notes.share", DisplayName = "Share Notes", Description = "Share notes with other users." }
        });

        await _context.Permissions.AddRangeAsync(defaultPermissions, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Seeded {Count} default permissions.", defaultPermissions.Count);
    }

    /// <summary>
    /// Seeds default system settings into the database.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for async operations</param>
    /// <remarks>
    /// Creates default system-wide settings with recommended values for:
    /// - Core system behavior (session timeout, registration, security)
    /// - File storage limits and behavior
    /// - Notification settings
    /// - Backup configuration
    /// 
    /// These settings can be modified by administrators after initialization.
    /// This operation is idempotent - existing settings are not duplicated.
    /// </remarks>
    private async Task SeedSystemSettingsAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Seeding default system settings...");

        var defaultSettings = new[]
        {
            // Core system settings
            new SystemSetting
            {
                Module = "dotnetcloud.core",
                Key = "SessionTimeout",
                Value = "3600",
                Description = "Session timeout in seconds (default: 1 hour)"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.core",
                Key = "EnableRegistration",
                Value = "true",
                Description = "Allow new user registration"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.core",
                Key = "RequireEmailVerification",
                Value = "true",
                Description = "Require email verification for new accounts"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.core",
                Key = "PasswordMinLength",
                Value = "8",
                Description = "Minimum password length"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.core",
                Key = "PasswordRequireUppercase",
                Value = "true",
                Description = "Require uppercase letters in passwords"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.core",
                Key = "PasswordRequireDigit",
                Value = "true",
                Description = "Require digits in passwords"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.core",
                Key = "PasswordRequireNonAlphanumeric",
                Value = "true",
                Description = "Require special characters in passwords"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.core",
                Key = "ClosedSystemEnabled",
                Value = "false",
                Description = "When true, self-registration is disabled and only administrators can create accounts"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.core",
                Key = "DemoModeEnabled",
                Value = "false",
                Description = "When true, self-registered accounts become trial accounts (10 MB, no email, auto-delete after 5 days)"
            },
            new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.DemoMaxActiveAccounts,
                Value = SystemSettingKeys.DemoMaxActiveAccountsDefault,
                Description =
                    $"Maximum number of enabled, unexpired demo accounts allowed at the same time " +
                    $"(clamp {SystemSettingKeys.DemoMaxActiveAccountsMin}-{SystemSettingKeys.DemoMaxActiveAccountsMax})"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.core",
                Key = "MaxLoginAttempts",
                Value = "5",
                Description = "Maximum failed login attempts before account lockout"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.core",
                Key = "LockoutDurationMinutes",
                Value = "15",
                Description = "Account lockout duration in minutes after max login attempts"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.core",
                Key = "AdminMfaRequired",
                Value = "false",
                Description = "When true, all administrator accounts must set up multi-factor authentication (TOTP) before accessing the system"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.core",
                Key = "MfaRequiredForAllUsers",
                Value = "false",
                Description = "When true, every user must set up multi-factor authentication (TOTP) before accessing the system"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.core",
                Key = "PresenceIdleTimeoutMinutes",
                Value = "3",
                Description = "Presence idle threshold in minutes — a connected user with no real interaction for this long shows as Away/yellow (clamp 1-60)"
            },
            new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.ModuleStoreIndexUrl,
                Value = SystemSettingKeys.ModuleStoreIndexUrlDefault,
                Description = SystemSettingKeys.ModuleStoreIndexUrlDescription
            },
            // Admin email notifications (configured on /admin/email-notifications; the password row
            // is written encrypted through the dedicated endpoint and never through the generic API).
            new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.AdminEmailEnabled,
                Value = SystemSettingKeys.AdminEmailEnabledDefault,
                Description = "When true, administrator notification emails are sent for subscribed events"
            },
            new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.AdminEmailHost,
                Value = SystemSettingKeys.AdminEmailHostDefault,
                Description = "SMTP hostname used for administrator notification emails"
            },
            new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.AdminEmailPort,
                Value = SystemSettingKeys.AdminEmailPortDefault,
                Description = "SMTP port used for administrator notification emails (1-65535)"
            },
            new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.AdminEmailSecurity,
                Value = SystemSettingKeys.AdminEmailSecurityDefault,
                Description = "SMTP transport security: StartTls, SslOnConnect or None (None requires no username)"
            },
            new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.AdminEmailUsername,
                Value = SystemSettingKeys.AdminEmailUsernameDefault,
                Description = "SMTP authentication username (empty = no SMTP AUTH)"
            },
            new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.AdminEmailPassword,
                Value = SystemSettingKeys.AdminEmailPasswordDefault,
                Description = "SMTP authentication password (encrypted at rest; write-only via the admin email notifications API)"
            },
            new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.AdminEmailFromAddress,
                Value = SystemSettingKeys.AdminEmailFromAddressDefault,
                Description = "From address of administrator notification emails (also Reply-To)"
            },
            new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.AdminEmailFromName,
                Value = SystemSettingKeys.AdminEmailFromNameDefault,
                Description = "From display name of administrator notification emails"
            },
            new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.AdminEmailBaseUrl,
                Value = SystemSettingKeys.AdminEmailBaseUrlDefault,
                Description = "Public base URL used for links in administrator notification emails"
            },
            new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.AdminEmailNotifySecurity,
                Value = SystemSettingKeys.AdminEmailNotifyDefault,
                Description = "When true, security and access events are emailed to administrators"
            },
            new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.AdminEmailNotifyUsers,
                Value = SystemSettingKeys.AdminEmailNotifyDefault,
                Description = "When true, user lifecycle events (new user, user deleted) are emailed to administrators"
            },
            new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.AdminEmailNotifyModules,
                Value = SystemSettingKeys.AdminEmailNotifyDefault,
                Description = "When true, module and store events are emailed to administrators"
            },
            new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.AdminEmailNotifySystem,
                Value = SystemSettingKeys.AdminEmailNotifyDefault,
                Description = "When true, system events (backup, database, restart, key rotation) are emailed to administrators"
            },
            new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.AdminEmailExtraRecipients,
                Value = SystemSettingKeys.AdminEmailExtraRecipientsDefault,
                Description = "Optional comma-separated extra administrator email recipients"
            },
            new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.AdminEmailDailyRelayLimit,
                Value = SystemSettingKeys.AdminEmailDailyRelayLimitDefault,
                Description = "SMTP provider daily relay limit for the rolling 24-hour window (0 = no limit; one relay per recipient)"
            },
            new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.AdminEmailRelayUsage,
                Value = SystemSettingKeys.AdminEmailRelayUsageDefault,
                Description = "Internal rolling 24-hour administrator email relay usage (read-only; written by the relay counter)"
            },

            // Files module settings
            new SystemSetting
            {
                Module = "dotnetcloud.files",
                Key = "MaxUploadSizeBytes",
                Value = "104857600",
                Description = "Maximum file upload size in bytes (default: 100 MB)"
            },
            // File versioning policy — the admin-editable overlay for Files:VersionRetention, written by
            // Admin → File Settings (/admin/files) and read by the Files module. The legacy
            // EnableVersioning / MaxVersionsPerFile rows were never read by any code path, so they are
            // replaced by these keys instead of leaving a second, dead copy of the same settings.
            new SystemSetting
            {
                Module = "dotnetcloud.files",
                Key = "VersionRetention:Enabled",
                Value = "true",
                Description = "Record file version history (false = keep only the current version of each file)"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.files",
                Key = "VersionRetention:MaxNumber",
                Value = "50",
                Description = "Maximum versions kept per file (0 = unlimited)"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.files",
                Key = "VersionRetention:MaxDays",
                Value = "0",
                Description = "Delete unlabeled file versions older than this many days (0 = keep indefinitely)"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.files",
                Key = "EnableDeduplication",
                Value = "true",
                Description = "Enable file deduplication to save storage"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.files",
                Key = "DefaultQuotaGB",
                Value = "10",
                Description = "Default storage quota per user in GB"
            },

            // Notifications module settings
            new SystemSetting
            {
                Module = "dotnetcloud.notifications",
                Key = "EmailEnabled",
                Value = "false",
                Description = "Enable email notifications (requires SMTP configuration)"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.notifications",
                Key = "PushEnabled",
                Value = "false",
                Description = "Enable push notifications to mobile devices"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.notifications",
                Key = "EmailProvider",
                Value = "smtp",
                Description = "Email provider type (smtp, sendgrid, mailgun)"
            },

            // Backup settings
            new SystemSetting
            {
                Module = "dotnetcloud.backup",
                Key = "EnableAutoBackup",
                Value = "false",
                Description = "Enable automatic backups"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.backup",
                Key = "BackupSchedule",
                Value = "0 2 * * *",
                Description = "Backup schedule in cron format (default: 2 AM daily)"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.backup",
                Key = "BackupRetentionDays",
                Value = "30",
                Description = "Number of days to retain backups"
            },

            // Security settings
            new SystemSetting
            {
                Module = "dotnetcloud.security",
                Key = "EnableTwoFactor",
                Value = "true",
                Description = "Allow users to enable two-factor authentication"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.security",
                Key = "RequireTwoFactorForAdmins",
                Value = "true",
                Description = "Require two-factor authentication for administrator accounts"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.security",
                Key = "EnableWebAuthn",
                Value = "true",
                Description = "Enable WebAuthn/Passkey support"
            },

            // The AI module's provider settings are NOT seeded here. Since Track C the module is
            // sandboxed, so its settings live in the module settings plane (ModuleSettings, managed
            // through the admin module page) and the module reads them over the module API. Seeding
            // them as core system settings would create a second source of truth nothing reads.

            // Chat module limits — enforced when a message or attachment is written.
            new SystemSetting
            {
                Module = "dotnetcloud.chat",
                Key = "Limits:MaxMessageLength",
                Value = "10000",
                Description = "Maximum number of characters in a chat message"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.chat",
                Key = "Limits:MaxMessagesPerChannel",
                Value = "0",
                Description = "Maximum live messages retained per channel (0 = unlimited); the oldest messages expire once exceeded"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.chat",
                Key = "Limits:MaxAttachmentsPerMessage",
                Value = "10",
                Description = "Maximum number of attachments on a single chat message"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.chat",
                Key = "Limits:MaxAttachmentsPerChannel",
                Value = "0",
                Description = "Maximum number of attachments per channel (0 = unlimited); new attachments are rejected once reached"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.chat",
                Key = "Limits:MaxAttachmentSizeMb",
                Value = "10",
                Description = "Maximum size of a single chat attachment in megabytes"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.chat",
                Key = "Limits:MaxAttachmentStoragePerChannelMb",
                Value = "0",
                Description = "Maximum total attachment storage per channel in megabytes (0 = unlimited)"
            },

            // Chat module retention/archiving — applied by the background sweep.
            new SystemSetting
            {
                Module = "dotnetcloud.chat",
                Key = "Retention:Enabled",
                Value = "false",
                Description = "When true, the background sweep archives or purges messages that pass the lifetime or per-channel message limit"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.chat",
                Key = "Retention:MessageLifetimeDays",
                Value = "0",
                Description = "Age in days after which chat messages expire (0 = keep forever)"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.chat",
                Key = "Retention:Mode",
                Value = "Archive",
                Description = "What happens to expired messages: 'Archive' (hide but keep) or 'Purge' (permanently delete)"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.chat",
                Key = "Retention:ArchiveAttachments",
                Value = "true",
                Description = "When true, attachments of archived messages are retained; when false their records are deleted"
            },
            new SystemSetting
            {
                Module = "dotnetcloud.chat",
                Key = "Retention:SweepIntervalMinutes",
                Value = "60",
                Description = "How often the chat retention sweep runs, in minutes"
            }
        };

        // Load existing setting keys to avoid duplicates
        var existingKeys = await _context.SystemSettings
            .Select(s => s.Module + "|" + s.Key)
            .ToHashSetAsync(cancellationToken);

        // The module store index URL is fixed to the official URL. Migrate any previously stored
        // row (for example a blank or incorrect administrator override) back to the official value.
        var existingStoreSetting = await _context.SystemSettings
            .FirstOrDefaultAsync(
                s => s.Module == SystemSettingKeys.CoreModule && s.Key == SystemSettingKeys.ModuleStoreIndexUrl,
                cancellationToken);

        var storeSettingChanged = false;
        if (existingStoreSetting is not null
            && (!string.Equals(existingStoreSetting.Value, SystemSettingKeys.ModuleStoreIndexUrlDefault, StringComparison.Ordinal)
                || !string.Equals(existingStoreSetting.Description, SystemSettingKeys.ModuleStoreIndexUrlDescription, StringComparison.Ordinal)))
        {
            existingStoreSetting.Value = SystemSettingKeys.ModuleStoreIndexUrlDefault;
            existingStoreSetting.Description = SystemSettingKeys.ModuleStoreIndexUrlDescription;
            existingStoreSetting.UpdatedAt = DateTime.UtcNow;
            storeSettingChanged = true;
        }

        var newSettings = defaultSettings
            .Where(s => !existingKeys.Contains(s.Module + "|" + s.Key))
            .ToArray();

        if (newSettings.Length == 0)
        {
            if (storeSettingChanged)
            {
                await _context.SaveChangesAsync(cancellationToken);
                _logger.LogInformation("Updated the fixed module store index URL setting to the official URL.");
            }
            else
            {
                _logger.LogInformation("All default system settings already exist. Nothing to seed.");
            }

            return;
        }

        await _context.SystemSettings.AddRangeAsync(newSettings, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Seeded {Count} new system settings ({Existing} already existed).",
            newSettings.Length, defaultSettings.Length - newSettings.Length);
    }

    /// <summary>
    /// Seeds a default organization if none exists.
    /// Every DotNetCloud instance requires at least one organization for team creation.
    /// </summary>
    private async Task SeedDefaultOrganizationAsync(CancellationToken cancellationToken)
    {
        var exists = await _context.Organizations.AnyAsync(cancellationToken);
        if (exists)
        {
            _logger.LogInformation("Organizations already exist. Skipping default organization seeding.");
            return;
        }

        var org = new Organization
        {
            Id = Guid.Parse("00000000-0000-0000-0000-000000000001"),
            Name = "Default",
            Description = "Default organization",
            CreatedAt = DateTime.UtcNow
        };

        _context.Organizations.Add(org);
        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Seeded default organization '{Name}' ({Id}).", org.Name, org.Id);
    }

    /// <summary>
    /// Ensures every organization has exactly one built-in <c>All Users</c> group.
    /// </summary>
    private async Task SeedBuiltInGroupsAsync(CancellationToken cancellationToken)
    {
        var organizations = await _context.Organizations
            .Where(o => !o.IsDeleted)
            .OrderBy(o => o.CreatedAt)
            .ToListAsync(cancellationToken);

        if (organizations.Count == 0)
        {
            _logger.LogInformation("No organizations available. Skipping built-in group seeding.");
            return;
        }

        var groups = await _context.Groups
            .Where(g => organizations.Select(o => o.Id).Contains(g.OrganizationId))
            .ToListAsync(cancellationToken);

        var createdCount = 0;
        var convertedCount = 0;

        foreach (var organization in organizations)
        {
            if (groups.Any(group => group.OrganizationId == organization.Id && group.IsAllUsersGroup))
                continue;

            var existingNamedGroup = groups.FirstOrDefault(group =>
                group.OrganizationId == organization.Id &&
                string.Equals(group.Name, Group.AllUsersGroupName, StringComparison.OrdinalIgnoreCase));

            if (existingNamedGroup is not null)
            {
                existingNamedGroup.IsAllUsersGroup = true;
                existingNamedGroup.Name = Group.AllUsersGroupName;
                existingNamedGroup.Description ??= "Built-in group containing all active organization members.";
                convertedCount++;
                continue;
            }

            var builtInGroup = new Group
            {
                Id = Guid.CreateVersion7(),
                OrganizationId = organization.Id,
                Name = Group.AllUsersGroupName,
                Description = "Built-in group containing all active organization members.",
                IsAllUsersGroup = true,
                CreatedAt = DateTime.UtcNow
            };

            _context.Groups.Add(builtInGroup);
            groups.Add(builtInGroup);
            createdCount++;
        }

        if (createdCount == 0 && convertedCount == 0)
        {
            _logger.LogInformation("Built-in All Users groups already exist for all organizations.");
            return;
        }

        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Ensured built-in All Users groups for organizations ({Created} created, {Converted} backfilled).",
            createdCount,
            convertedCount);
    }
}
