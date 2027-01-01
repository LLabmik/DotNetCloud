using DotNetCloud.Core.Data.Entities.Admin;
using DotNetCloud.Core.Data.Entities.Auth;
using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.Data.Entities.Modules;
using DotNetCloud.Core.Data.Entities.Organizations;
using DotNetCloud.Core.Data.Entities.Permissions;
using DotNetCloud.Core.Data.Entities.Settings;
using DotNetCloud.Core.Data.Entities.Notifications;
using DotNetCloud.Core.Data.Entities.Audit;
using DotNetCloud.Core.Data.Entities.Search;
using DotNetCloud.Core.Data.Configuration.Admin;
using DotNetCloud.Core.Data.Configuration.Search;
using DotNetCloud.Core.Data.Configuration.Identity;
using DotNetCloud.Core.Data.Configuration.Modules;
using DotNetCloud.Core.Data.Configuration.Organizations;
using DotNetCloud.Core.Data.Configuration.Permissions;
using DotNetCloud.Core.Data.Configuration.Settings;
using DotNetCloud.Core.Data.Configuration.Auth;
using DotNetCloud.Core.Data.Configuration.Notifications;
using DotNetCloud.Core.Data.Configuration.Audit;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Data.Interceptors;
using DotNetCloud.Core.Data.Configuration.Extensions;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using OpenIddict.EntityFrameworkCore;

namespace DotNetCloud.Core.Data.Context;

/// <summary>
/// Main database context for the DotNetCloud platform.
/// </summary>
/// <remarks>
/// This DbContext serves as the main data access layer for the entire DotNetCloud platform.
/// It extends IdentityDbContext to include ASP.NET Core Identity support with custom user
/// and role types using Guid as the primary key type.
///
/// <para>
/// <b>Entity Groups:</b>
/// <list type="bullet">
/// <item>Identity: ApplicationUser, ApplicationRole (ASP.NET Core Identity)</item>
/// <item>Organizations: Organization, Team, TeamMember, Group, GroupMember, OrganizationMember</item>
/// <item>Permissions: Permission, Role, RolePermission</item>
/// <item>Settings: SystemSetting, OrganizationSetting, UserSetting</item>
/// <item>Devices: UserDevice</item>
/// <item>Modules: InstalledModule, ModuleCapabilityGrant</item>
/// <item>Authentication: OpenIddictApplication, OpenIddictAuthorization, OpenIddictToken, OpenIddictScope</item>
/// </list>
/// </para>
///
/// <para>
/// <b>Multi-Database Support:</b>
/// <list type="bullet">
/// <item>PostgreSQL: Uses schemas (core.*, files.*) and snake_case naming</item>
/// <item>SQL Server: Uses schemas ([core], [files]) and PascalCase naming</item>
/// </list>
/// </para>
///
/// <para>
/// <b>Automatic Features:</b>
/// <list type="bullet">
/// <item>Timestamp management: CreatedAt, UpdatedAt automatically set via TimestampInterceptor</item>
/// <item>Soft-delete: Query filters applied for Organization, Team, Group entities</item>
/// <item>Concurrency: ConcurrencyToken properties configured for optimistic concurrency</item>
/// </list>
/// </para>
/// </remarks>
public class CoreDbContext : IdentityDbContext<ApplicationUser, ApplicationRole, Guid>
{
    private readonly ITableNamingStrategy _namingStrategy;

    /// <summary>
    /// Initializes a new instance of the <see cref="CoreDbContext"/> class.
    /// </summary>
    /// <param name="options">The options to be used by the DbContext.</param>
    /// <param name="namingStrategy">The naming strategy for table and column names.</param>
    public CoreDbContext(DbContextOptions<CoreDbContext> options, ITableNamingStrategy namingStrategy)
        : base(options)
    {
        _namingStrategy = namingStrategy ?? throw new ArgumentNullException(nameof(namingStrategy));
    }

    /// <summary>
    /// Gets the table naming strategy used by this context.
    /// </summary>
    public ITableNamingStrategy NamingStrategy => _namingStrategy;

    // Organization Hierarchy DbSets
    /// <summary>
    /// Gets or sets the Organizations DbSet.
    /// </summary>
    public DbSet<Organization> Organizations => Set<Organization>();

    /// <summary>
    /// Gets or sets the Teams DbSet.
    /// </summary>
    public DbSet<Team> Teams => Set<Team>();

    /// <summary>
    /// Gets or sets the TeamMembers DbSet.
    /// </summary>
    public DbSet<TeamMember> TeamMembers => Set<TeamMember>();

    /// <summary>
    /// Gets or sets the Groups DbSet.
    /// </summary>
    public DbSet<Group> Groups => Set<Group>();

    /// <summary>
    /// Gets or sets the GroupMembers DbSet.
    /// </summary>
    public DbSet<GroupMember> GroupMembers => Set<GroupMember>();

    /// <summary>
    /// Gets or sets the OrganizationMembers DbSet.
    /// </summary>
    public DbSet<OrganizationMember> OrganizationMembers => Set<OrganizationMember>();

    // Permission System DbSets
    /// <summary>
    /// Gets or sets the Permissions DbSet.
    /// </summary>
    /// <remarks>
    /// Represents all available permissions in the system that can be assigned to roles.
    /// Includes both system-defined and custom permissions.
    /// </remarks>
    public DbSet<Permission> Permissions => Set<Permission>();

    /// <summary>
    /// Gets or sets the Roles DbSet.
    /// </summary>
    /// <remarks>
    /// NOTE: This uses 'new' to shadow IdentityDbContext&lt;...&gt;.Roles (which returns DbSet&lt;ApplicationRole&gt;).
    /// These are completely separate tables:
    ///   - this.Roles       → Permissions.Role entity (org role definitions, well-known GUIDs)
    ///   - base.Roles       → ApplicationRole entity (AspNetRoles, system-level Identity roles)
    /// Access base Identity roles via _context.Set&lt;ApplicationRole&gt;() or RoleManager&lt;ApplicationRole&gt;.
    /// </remarks>
    public new DbSet<Role> Roles => Set<Role>();

    /// <summary>
    /// Gets or sets the RolePermissions DbSet.
    /// </summary>
    /// <remarks>
    /// Represents the many-to-many junction table between Roles and Permissions.
    /// Used to define which permissions are assigned to each role.
    /// </remarks>
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();

    // Settings DbSets
    /// <summary>
    /// Gets or sets the SystemSettings DbSet.
    /// </summary>
    /// <remarks>
    /// Represents system-wide settings that apply across the entire DotNetCloud instance.
    /// System settings have a composite primary key (Module, Key) for efficient configuration management.
    /// </remarks>
    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();

    /// <summary>
    /// Gets or sets the AuditLogs DbSet.
    /// </summary>
    /// <remarks>
    /// Persistent, attributable audit trail of security-relevant operations (SOC 2 CC4).
    /// Entries are written by <c>AuditLogService</c> and purged by
    /// <c>AuditLogPurgeHostedService</c> per <c>core.AuditLogRetentionDays</c>.
    /// </remarks>
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    /// <summary>
    /// Gets or sets the OrganizationSettings DbSet.
    /// </summary>
    /// <remarks>
    /// Represents organization-scoped settings that can override system settings.
    /// Enables per-organization configuration for multi-tenant deployments.
    /// </remarks>
    public DbSet<OrganizationSetting> OrganizationSettings => Set<OrganizationSetting>();

    /// <summary>
    /// Gets or sets the UserSettings DbSet.
    /// </summary>
    /// <remarks>
    /// Represents user-scoped settings for personal preferences and configuration.
    /// Enables per-user customization of the application.
    /// Some settings may contain encrypted sensitive data.
    /// </remarks>
    public DbSet<UserSetting> UserSettings => Set<UserSetting>();

    // Device Registry DbSets
    /// <summary>
    /// Gets or sets the UserDevices DbSet.
    /// </summary>
    /// <remarks>
    /// Represents devices registered by users for accessing the DotNetCloud platform.
    /// Tracks device information, push notification tokens, and last activity.
    /// Used for device management, security monitoring, and presence tracking.
    /// </remarks>
    public DbSet<UserDevice> UserDevices => Set<UserDevice>();

    // Notifications DbSets
    /// <summary>
    /// Gets or sets the Notifications DbSet.
    /// </summary>
    /// <remarks>
    /// Represents persisted in-app notifications for users including shares,
    /// invitations, reminders, and mentions.
    /// </remarks>
    public DbSet<Notification> Notifications => Set<Notification>();

    // Admin Broadcast DbSets
    /// <summary>
    /// Gets or sets the AdminBroadcasts DbSet.
    /// </summary>
    /// <remarks>
    /// Represents administrator-authored messages broadcast to every logged-in user
    /// (e.g. a warning about an upcoming server reboot). Delivered as a dismissible
    /// modal to connected Blazor clients.
    /// </remarks>
    public DbSet<AdminBroadcast> AdminBroadcasts => Set<AdminBroadcast>();

    /// <summary>
    /// Gets or sets the AdminBroadcastDismissals DbSet.
    /// </summary>
    /// <remarks>
    /// Tracks which users have dismissed which broadcasts so a dismissed message is
    /// never shown again. Rows are cascade-deleted with their parent broadcast.
    /// </remarks>
    public DbSet<AdminBroadcastDismissal> AdminBroadcastDismissals => Set<AdminBroadcastDismissal>();

    /// <summary>
    /// Gets or sets the AdminCliHistoryEntries DbSet.
    /// </summary>
    /// <remarks>
    /// Per-administrator history of validated admin CLI commands (never interactive input).
    /// Rows are cascade-deleted with the owning administrator.
    /// </remarks>
    public DbSet<AdminCliHistoryEntry> AdminCliHistoryEntries => Set<AdminCliHistoryEntry>();

    // Module Registry DbSets
    /// <summary>
    /// Gets or sets the InstalledModules DbSet.
    /// </summary>
    /// <remarks>
    /// Represents modules installed in the DotNetCloud system.
    /// Tracks module versions, status (Enabled/Disabled/UpdateAvailable), and installation metadata.
    /// Used for module lifecycle management and update notifications.
    /// </remarks>
    public DbSet<InstalledModule> InstalledModules => Set<InstalledModule>();

    /// <summary>
    /// Gets or sets the ModuleCapabilityGrants DbSet.
    /// </summary>
    /// <remarks>
    /// Represents capability grants to installed modules.
    /// Tracks which capabilities (IUserDirectory, IStorageProvider, etc.) are granted to modules and when.
    /// Enables capability-based security at the database level.
    /// </remarks>
    public DbSet<ModuleCapabilityGrant> ModuleCapabilityGrants => Set<ModuleCapabilityGrant>();

    /// <summary>
    /// Gets or sets the ModuleDataStores DbSet.
    /// </summary>
    /// <remarks>
    /// Represents the provisioned schema + scoped principal for a sandboxed module, including the
    /// DataProtection-encrypted connection string handed to the module process at launch.
    /// </remarks>
    public DbSet<ModuleDataStore> ModuleDataStores => Set<ModuleDataStore>();

    /// <summary>
    /// Gets or sets the ModuleSettings DbSet.
    /// </summary>
    /// <remarks>
    /// Per-module key/value settings, namespaced by the authenticated module identity. Backs the
    /// <c>IModuleSettings</c> capability for modules that declare <c>dataStore: "none"</c>.
    /// </remarks>
    public DbSet<ModuleSetting> ModuleSettings => Set<ModuleSetting>();

    /// <summary>
    /// Gets or sets the ModuleQuotas DbSet.
    /// </summary>
    /// <remarks>
    /// Effective resource limits per module: kernel (memory/CPU/pids), database connections,
    /// API rates and measured storage ceilings.
    /// </remarks>
    public DbSet<ModuleQuota> ModuleQuotas => Set<ModuleQuota>();

    /// <summary>
    /// Gets or sets the UserErasureRequests DbSet.
    /// </summary>
    /// <remarks>
    /// Tracks account-deletion fan-out to every module; account deletion does not complete until
    /// each reachable module acknowledges the erasure.
    /// </remarks>
    public DbSet<UserErasureRequest> UserErasureRequests => Set<UserErasureRequest>();

    /// <summary>
    /// Gets or sets the ModuleUserErasures DbSet.
    /// </summary>
    /// <remarks>
    /// Per-module progress within a <see cref="UserErasureRequest"/>.
    /// </remarks>
    public DbSet<ModuleUserErasure> ModuleUserErasures => Set<ModuleUserErasure>();

    /// <summary>
    /// Gets or sets the ModuleUserConsents DbSet.
    /// </summary>
    /// <remarks>
    /// Per-user approval of a module's declared scopes. One row per (module, user, scope); the
    /// consent plane decides whose personal data a capability-granted module may read.
    /// </remarks>
    public DbSet<ModuleUserConsent> ModuleUserConsents => Set<ModuleUserConsent>();

    /// <summary>
    /// Gets or sets the ModuleShareLinks DbSet.
    /// </summary>
    /// <remarks>
    /// Core-issued, revocable read-only public share links for module-owned resources.
    /// </remarks>
    public DbSet<ModuleShareLink> ModuleShareLinks => Set<ModuleShareLink>();

    // Authentication (OpenIddict) DbSets
    /// <summary>
    /// Gets or sets the OpenIddict Applications DbSet.
    /// </summary>
    /// <remarks>
    /// Represents OAuth2/OIDC client applications registered in the system.
    /// Includes client IDs, secrets, redirect URIs, and permissions.
    /// </remarks>
    public DbSet<OpenIddictApplication> OpenIddictApplications => Set<OpenIddictApplication>();

    /// <summary>
    /// Gets or sets the OpenIddict Authorizations DbSet.
    /// </summary>
    /// <remarks>
    /// Represents user consents/authorizations granted to applications.
    /// Tracks which users have authorized which applications with specific scopes.
    /// </remarks>
    public DbSet<OpenIddictAuthorization> OpenIddictAuthorizations => Set<OpenIddictAuthorization>();

    /// <summary>
    /// Gets or sets the OpenIddict Tokens DbSet.
    /// </summary>
    /// <remarks>
    /// Represents OAuth2/OIDC tokens (access tokens, refresh tokens, ID tokens, authorization codes).
    /// Used for token validation, revocation, and audit trails.
    /// </remarks>
    public DbSet<OpenIddictToken> OpenIddictTokens => Set<OpenIddictToken>();

    /// <summary>
    /// Gets or sets the OpenIddict Scopes DbSet.
    /// </summary>
    /// <remarks>
    /// Represents available OAuth2/OIDC scopes that applications can request.
    /// Includes both standard OIDC scopes (openid, profile, email) and custom scopes.
    /// </remarks>
    public DbSet<OpenIddictScope> OpenIddictScopes => Set<OpenIddictScope>();

    /// <summary>
    /// Gets the TOTP backup codes for users.
    /// </summary>
    /// <remarks>
    /// Stores hashed single-use backup codes that users can use when their authenticator
    /// app is unavailable. Each code can only be used once.
    /// </remarks>
    public DbSet<UserBackupCode> UserBackupCodes => Set<UserBackupCode>();

    /// <summary>
    /// Gets the FIDO2/WebAuthn passkey credentials registered by users.
    /// </summary>
    /// <remarks>
    /// Stores public key credentials for passwordless authentication.
    /// Each credential is device-specific and tied to a user account.
    /// </remarks>
    public DbSet<FidoCredential> FidoCredentials => Set<FidoCredential>();

    // Search DbSets
    /// <summary>The centralized full-text search index entries.</summary>
    public DbSet<SearchIndexEntry> SearchIndexEntries => Set<SearchIndexEntry>();

    /// <summary>Search reindex job tracking records.</summary>
    public DbSet<IndexingJob> IndexingJobs => Set<IndexingJob>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Configure specific entity models
        // (Naming strategy is applied in each entity configuration)
        ConfigureIdentityModels(modelBuilder);
        ConfigureOrganizationModels(modelBuilder);
        ConfigurePermissionModels(modelBuilder);
        ConfigureSettingModels(modelBuilder);
        ConfigureDeviceModels(modelBuilder);
        ConfigureNotificationModels(modelBuilder);
        ConfigureAdminBroadcastModels(modelBuilder);
        ConfigureAuditModels(modelBuilder);
        ConfigureSearchModels(modelBuilder);
        ConfigureModuleModels(modelBuilder);
        ConfigureAuthenticationModels(modelBuilder);

        // Apply provider-specific JSON column types for serialized properties.
        // PostgreSQL uses native 'jsonb'; SQL Server uses 'nvarchar(max)';
        // emit the wrong DDL type for non-PostgreSQL providers.
        ApplyJsonColumnTypes(modelBuilder);

        // Apply UUIDv7 value generation to all Guid primary key properties,
        // and add NEWSEQUENTIALID() defaults for SQL Server.
        SequentialGuidConfigurationExtensions.ApplySequentialGuidDefaults(modelBuilder, _namingStrategy.Provider);

        // Filtered index for demo-user cleanup queries. SQL Server forbids CAST() in
        // filtered-index WHERE clauses, so the bool literal differs by provider:
        //   PostgreSQL: "IsDemoUser" = true
        //   SQL Server: [IsDemoUser] = 1
        // A single raw HasFilter string cannot be valid for both, so it is set here where
        // the provider (naming strategy) is known. This keeps SQL Server EnsureCreated
        // and fresh SQL Server schema creation working.
        var isDemoUserFilter = _namingStrategy.Provider == DatabaseProvider.PostgreSQL
            ? "\"IsDemoUser\" = true"
            : "[IsDemoUser] = 1";
        modelBuilder.Entity<ApplicationUser>()
            .HasIndex(u => u.IsDemoUser)
            .HasDatabaseName("IX_ApplicationUsers_IsDemoUser")
            .HasFilter(isDemoUserFilter);
    }

    /// <summary>
    /// Configures identity entities.
    /// Includes ApplicationUser and ApplicationRole.
    /// </summary>
    private void ConfigureIdentityModels(ModelBuilder modelBuilder)
    {
        // Apply configurations for all identity entities
        modelBuilder.ApplyConfiguration(new ApplicationUserConfiguration());
        modelBuilder.ApplyConfiguration(new ApplicationRoleConfiguration());
    }

    /// <summary>
    /// Configures organization and team hierarchy entities.
    /// Includes Organization, Team, TeamMember, Group, GroupMember, and OrganizationMember.
    /// </summary>
    private void ConfigureOrganizationModels(ModelBuilder modelBuilder)
    {
        // Apply configurations for all organization entities
        modelBuilder.ApplyConfiguration(new OrganizationConfiguration());
        modelBuilder.ApplyConfiguration(new TeamConfiguration());
        modelBuilder.ApplyConfiguration(new TeamMemberConfiguration());
        modelBuilder.ApplyConfiguration(new GroupConfiguration());
        modelBuilder.ApplyConfiguration(new GroupMemberConfiguration());
        modelBuilder.ApplyConfiguration(new OrganizationMemberConfiguration());
    }

    /// <summary>
    /// Configures permission and role entities.
    /// Includes Permission, Role, and RolePermission.
    /// </summary>
    private void ConfigurePermissionModels(ModelBuilder modelBuilder)
    {
        // Apply configurations for all permission entities
        modelBuilder.ApplyConfiguration(new PermissionConfiguration());
        modelBuilder.ApplyConfiguration(new RoleConfiguration());
        modelBuilder.ApplyConfiguration(new RolePermissionConfiguration());
    }

    /// <summary>
    /// Configures setting entities.
    /// Includes SystemSetting, OrganizationSetting, and UserSetting.
    /// </summary>
    private void ConfigureSettingModels(ModelBuilder modelBuilder)
    {
        // Apply configurations for all settings entities
        modelBuilder.ApplyConfiguration(new SystemSettingConfiguration());
        modelBuilder.ApplyConfiguration(new OrganizationSettingConfiguration());
        modelBuilder.ApplyConfiguration(new UserSettingConfiguration());
    }

    /// <summary>
    /// Configures audit trail entities.
    /// Includes <see cref="AuditLog"/> for the persisted audit trail (SOC 2 CC4).
    /// </summary>
    private void ConfigureAuditModels(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new AuditLogConfiguration());
    }

    /// <summary>
    /// Configures the full-text search index entities.
    /// </summary>
    private void ConfigureSearchModels(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new SearchIndexEntryConfiguration());
        modelBuilder.ApplyConfiguration(new IndexingJobConfiguration());
    }

    /// <summary>
    /// Configures device and session entities.
    /// Includes UserDevice for tracking user devices.
    /// </summary>
    private void ConfigureDeviceModels(ModelBuilder modelBuilder)
    {
        // Apply configurations for all device entities
        modelBuilder.ApplyConfiguration(new UserDeviceConfiguration());
    }

    /// <summary>
    /// Configures notification entities.
    /// </summary>
    private void ConfigureNotificationModels(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new NotificationConfiguration());
    }

    /// <summary>
    /// Configures administrator broadcast entities.
    /// Includes AdminBroadcast and AdminBroadcastDismissal.
    /// </summary>
    private void ConfigureAdminBroadcastModels(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new AdminBroadcastConfiguration());
        modelBuilder.ApplyConfiguration(new AdminBroadcastDismissalConfiguration());
        modelBuilder.ApplyConfiguration(new AdminCliHistoryEntryConfiguration());
    }

    /// <summary>
    /// Configures module registry and capability grant entities.
    /// Includes InstalledModule and ModuleCapabilityGrant.
    /// </summary>
    private void ConfigureModuleModels(ModelBuilder modelBuilder)
    {
        // Apply configurations for all module entities
        modelBuilder.ApplyConfiguration(new InstalledModuleConfiguration());
        modelBuilder.ApplyConfiguration(new ModuleCapabilityGrantConfiguration());
        modelBuilder.ApplyConfiguration(new ModuleDataStoreConfiguration());
        modelBuilder.ApplyConfiguration(new ModuleSettingConfiguration());
        modelBuilder.ApplyConfiguration(new ModuleQuotaConfiguration());
        modelBuilder.ApplyConfiguration(new UserErasureRequestConfiguration());
        modelBuilder.ApplyConfiguration(new ModuleUserErasureConfiguration());
        modelBuilder.ApplyConfiguration(new ModuleUserConsentConfiguration());
        modelBuilder.ApplyConfiguration(new ModuleShareLinkConfiguration());
    }

    /// <summary>
    /// Configures authentication entities (OpenIddict, UserBackupCode, FidoCredential).
    /// </summary>
    /// <remarks>
    /// Uses OpenIddict's built-in EF Core model builder (<c>UseOpenIddict</c>) for the four
    /// OAuth2/OIDC entity types, then overrides table names to match the project's naming strategy.
    /// </remarks>
    private void ConfigureAuthenticationModels(ModelBuilder modelBuilder)
    {
        // Register OpenIddict's built-in entity configurations for our custom entity types
        modelBuilder.UseOpenIddict<
            OpenIddictApplication,
            OpenIddictAuthorization,
            OpenIddictScope,
            OpenIddictToken,
            Guid>();

        // Override table names using the active naming strategy (PostgreSQL: schema + snake_case,
        // SQL Server: schema + PascalCase)
        ApplyTableName<OpenIddictApplication>(modelBuilder, "OpenIddictApplications", "core");
        ApplyTableName<OpenIddictAuthorization>(modelBuilder, "OpenIddictAuthorizations", "core");
        ApplyTableName<OpenIddictScope>(modelBuilder, "OpenIddictScopes", "core");
        ApplyTableName<OpenIddictToken>(modelBuilder, "OpenIddictTokens", "core");

        // Apply configurations for new auth entities
        modelBuilder.ApplyConfiguration(new UserBackupCodeConfiguration());
        modelBuilder.ApplyConfiguration(new FidoCredentialConfiguration());
    }

    /// <summary>
    /// Applies provider-specific column types for JSON-serialized properties.
    /// </summary>
    /// <remarks>
    /// Properties that store JSON (e.g., RoleIds as a serialized list) need different
    /// column types per provider: <c>jsonb</c> for PostgreSQL (enables native JSON operators),
    /// <c>nvarchar(max)</c> for SQL Server.
    /// </remarks>
    private void ApplyJsonColumnTypes(ModelBuilder modelBuilder)
    {
        var columnType = _namingStrategy.Provider switch
        {
            Naming.DatabaseProvider.PostgreSQL => "jsonb",
            Naming.DatabaseProvider.SqlServer => "nvarchar(max)",
            _ => "nvarchar(max)",
        };

        modelBuilder.Entity<OrganizationMember>()
            .Property(om => om.RoleIds)
            .HasColumnType(columnType);

        modelBuilder.Entity<TeamMember>()
            .Property(tm => tm.RoleIds)
            .HasColumnType(columnType);
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        base.OnConfiguring(optionsBuilder);

        // Add TimestampInterceptor for automatic timestamp management
        optionsBuilder.AddInterceptors(new TimestampInterceptor());

        // EF Core 9+ throws InvalidOperationException at MigrateAsync when the model
        // differs from the last migration snapshot. OpenIddict's UseOpenIddict<>()
        // registers model configuration that the EF tooling cannot fully round-trip
        // through the snapshot (NullReferenceException in IColumn.TryGetDefaultValue),
        // producing a false-positive pending-changes detection.
        // Downgrade to a log warning so MigrateAsync succeeds.
        // See: https://learn.microsoft.com/ef/core/what-is-new/ef-core-9.0/breaking-changes#pending-model-changes
        optionsBuilder.ConfigureWarnings(w =>
            w.Log(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));
    }

    /// <summary>
    /// Applies the active naming strategy to an entity's table mapping.
    /// </summary>
    /// <remarks>
    /// For schema-supporting databases (PostgreSQL, SQL Server) the entity name is converted
    /// using <see cref="ITableNamingStrategy.GetColumnName"/> and the schema is taken from
    /// <see cref="ITableNamingStrategy.GetSchemaForModule"/>.
    /// The full prefixed table name is returned by
    /// <see cref="ITableNamingStrategy.GetTableName"/>.
    /// </remarks>
    private void ApplyTableName<TEntity>(ModelBuilder modelBuilder, string entityName, string module)
        where TEntity : class
    {
        var schema = _namingStrategy.GetSchemaForModule(module);
        if (schema is not null)
        {
            // Schema-supporting provider: table name without the schema prefix
            var tableName = _namingStrategy.GetColumnName(entityName);
            modelBuilder.Entity<TEntity>().ToTable(tableName, schema);
        }
        else
        {
            var tableName = _namingStrategy.GetTableName(entityName, module);
            modelBuilder.Entity<TEntity>().ToTable(tableName);
        }
    }
}
