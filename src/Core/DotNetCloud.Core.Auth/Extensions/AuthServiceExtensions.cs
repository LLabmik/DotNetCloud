using DotNetCloud.Core.Auth.Authorization;
using DotNetCloud.Core.Auth.Capabilities;
using DotNetCloud.Core.Auth.Configuration;
using DotNetCloud.Core.Auth.Security;
using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Auth;
using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Auth.Extensions;

/// <summary>
/// Extension methods for registering DotNetCloud authentication and authorization services.
/// </summary>
public static class AuthServiceExtensions
{
    /// <summary>
    /// Registers all DotNetCloud authentication and authorization services.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="config">Application configuration used to bind <see cref="AuthOptions"/>.</param>
    /// <returns>The same <see cref="IServiceCollection"/> for chaining.</returns>
    /// <remarks>
    /// Registers:
    /// <list type="bullet">
    /// <item>ASP.NET Core Identity (custom password policy, lockout, user validation)</item>
    /// <item>OpenIddict core with EF Core store (custom entities, Guid key)</item>
    /// <item>OpenIddict server (token/authorize/logout/userinfo/introspect/revoke endpoints,
    ///       JWT access tokens, standard OIDC scopes, PKCE required for public clients)</item>
    /// <item>OpenIddict validation (local token validation)</item>
    /// <item><see cref="IAuthService"/> and <see cref="IMfaService"/> as scoped services</item>
    /// <item><see cref="IClaimsTransformation"/> for per-request claim enrichment</item>
    /// <item>Authorization policies via <see cref="AuthorizationPolicies"/></item>
    /// <item>Capability implementations: <see cref="IUserDirectory"/>, <see cref="IUserManager"/>,
    ///       <see cref="ICurrentUserContext"/></item>
    /// </list>
    /// </remarks>
    public static IServiceCollection AddDotNetCloudAuth(
        this IServiceCollection services,
        IConfiguration config)
    {
        // -----------------------------------------------------------------
        // Bind options
        // -----------------------------------------------------------------
        services.Configure<AuthOptions>(config.GetSection(AuthOptions.SectionName));
        var authOptions = config.GetSection(AuthOptions.SectionName).Get<AuthOptions>()
            ?? new AuthOptions();

        // -----------------------------------------------------------------
        // ASP.NET Core Identity
        // -----------------------------------------------------------------
        services.AddIdentity<ApplicationUser, ApplicationRole>(options =>
        {
            // Password requirements
            options.Password.RequireDigit = true;
            options.Password.RequireLowercase = true;
            options.Password.RequireUppercase = true;
            options.Password.RequireNonAlphanumeric = true;
            options.Password.RequiredLength = 8;

            // Lockout
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            options.Lockout.AllowedForNewUsers = true;

            // Email
            options.User.RequireUniqueEmail = true;
            options.SignIn.RequireConfirmedEmail = false;

            // Usernames may contain letters, digits, '-', '.', '_' only.
            // '@' and '+' are excluded so a username can never look like an email address.
            options.User.AllowedUserNameCharacters =
                "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._";
        })
        .AddEntityFrameworkStores<CoreDbContext>()
        .AddDefaultTokenProviders();

        // Development escape hatch for local http:// instances; production stays Secure-always.
        var allowInsecureCookies = config.GetValue("Security:AllowInsecureCookies", false);

        services.ConfigureApplicationCookie(options =>
        {
            // Blazor UI login route lives under /auth/login, not the Identity default /Account/Login.
            options.LoginPath = "/auth/login";
            options.AccessDeniedPath = "/auth/login";
            options.ReturnUrlParameter = "returnUrl";

            // Session lifetime: persistent cookies expire after 24 hours of inactivity.
            // Sliding expiration resets the clock on each request, so idle sessions
            // eventually force re-auth even with persistent cookies.
            options.ExpireTimeSpan = TimeSpan.FromHours(24);
            options.SlidingExpiration = true;

            // Cookie security hardening
            options.Cookie.Name = ".AspNetCore.Identity.Application";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.Cookie.SecurePolicy = allowInsecureCookies
                ? CookieSecurePolicy.SameAsRequest
                : CookieSecurePolicy.Always;
            options.Cookie.IsEssential = true;
        });

        // -----------------------------------------------------------------
        // OpenIddict
        // -----------------------------------------------------------------
        services.AddOpenIddict()
            .AddCore(options =>
            {
                options.UseEntityFrameworkCore()
                    .UseDbContext<CoreDbContext>()
                    .ReplaceDefaultEntities<
                        OpenIddictApplication,
                        OpenIddictAuthorization,
                        OpenIddictScope,
                        OpenIddictToken,
                        Guid>();
            })
            .AddServer(options =>
            {
                // Endpoints
                options.SetTokenEndpointUris("/connect/token");
                options.SetAuthorizationEndpointUris("/connect/authorize");
                options.SetUserInfoEndpointUris("/connect/userinfo");
                options.SetIntrospectionEndpointUris("/connect/introspect");
                options.SetRevocationEndpointUris("/connect/revoke");

                // Supported flows
                options.AllowAuthorizationCodeFlow();
                options.AllowRefreshTokenFlow();
                options.AllowClientCredentialsFlow();
                options.AllowDeviceAuthorizationFlow();

                // Device authorization endpoint for browser extension OAuth2 Device Grant
                options.SetDeviceAuthorizationEndpointUris("/connect/device");
                // End-user verification endpoint (where users enter the device user code)
                options.SetEndUserVerificationEndpointUris("/connect/deviceverify");

                // PKCE required for public clients
                options.RequireProofKeyForCodeExchange();

                // Scopes — the single catalog shared by the consent plane, the module clients and
                // token-introspection filtering. Adding a scope happens in one place.
                options.RegisterScopes([.. DotNetCloud.Core.Modules.ModuleScopes.RegisteredScopes]);

                // Token lifetimes
                options.SetAccessTokenLifetime(
                    TimeSpan.FromMinutes(authOptions.AccessTokenLifetimeMinutes));
                options.SetRefreshTokenLifetime(
                    TimeSpan.FromDays(authOptions.RefreshTokenLifetimeDays));

                // Persistent RSA keys for token signing and encryption.
                // Keys are stored as PEM files so they survive server restarts.
                // Multiple keys are supported — after automated rotation, all keys
                // in the oidc-keys directory are loaded and registered. OpenIddict
                // uses the most recent key for signing and accepts older keys for
                // verification during the grace period.
                var dataRoot = Environment.GetEnvironmentVariable("DOTNETCLOUD_DATA_DIR");
                var oidcKeysDir = Path.Combine(
                    !string.IsNullOrWhiteSpace(dataRoot) ? dataRoot : AppContext.BaseDirectory,
                    "oidc-keys");

                using var loggerFactory = LoggerFactory.Create(b => b.AddConsole());
                var keyLogger = loggerFactory.CreateLogger("DotNetCloud.OidcKeys");

                // Load signing keys — all keys in the directory with the signing-key prefix
                var signingKeys = OidcKeyManager.LoadAllKeys(oidcKeysDir, OidcKeyManager.SigningKeyPrefix, keyLogger);
                if (signingKeys.Count == 0)
                {
                    // First run: create the initial signing key using the legacy filename
                    var initialKey = OidcKeyManager.LoadOrCreateKey(
                        Path.Combine(oidcKeysDir, "signing-key.pem"), keyLogger);
                    signingKeys.Add(initialKey);
                }

                foreach (var key in signingKeys)
                {
                    options.AddSigningKey(key);
                }

                // Load encryption keys
                var encryptionKeys = OidcKeyManager.LoadAllKeys(oidcKeysDir, OidcKeyManager.EncryptionKeyPrefix, keyLogger);
                if (encryptionKeys.Count == 0)
                {
                    var initialKey = OidcKeyManager.LoadOrCreateKey(
                        Path.Combine(oidcKeysDir, "encryption-key.pem"), keyLogger);
                    encryptionKeys.Add(initialKey);
                }

                foreach (var key in encryptionKeys)
                {
                    options.AddEncryptionKey(key);
                }

                keyLogger.LogInformation(
                    "Loaded {SigningKeyCount} signing key(s) and {EncryptionKeyCount} encryption key(s) from {OidcKeysDir}.",
                    signingKeys.Count, encryptionKeys.Count, oidcKeysDir);

                // Access tokens are encrypted (JWE) using the shared RSA encryption keys.
                // The gRPC introspection service uses TokenDecryptionKeyResolver to decrypt them.
                // Clients receive the raw JWE token string and send it in the Authorization header.

                options.UseAspNetCore()
                    .EnableTokenEndpointPassthrough()
                    .EnableAuthorizationEndpointPassthrough()
                    .EnableUserInfoEndpointPassthrough()
                    .EnableStatusCodePagesIntegration();
            })
            .AddValidation(options =>
            {
                options.UseLocalServer();

                // Access tokens are otherwise trusted until they expire. Without this a disabled or
                // deleted account keeps working for up to AccessTokenLifetimeMinutes (60 by default),
                // even though the invalidation path revoked its tokens.
                options.EnableTokenEntryValidation();

                options.UseAspNetCore();
            });

        // Configure default authentication to support both cookies (browser/Blazor)
        // and Bearer tokens (desktop/mobile clients via OpenIddict validation).
        // Without this, Core.Server's middleware (including the global rate limiter)
        // treats all Bearer token requests as anonymous because the default
        // scheme only handles cookies. The rate limiter then falls back to
        // IP-based limiting (100 req/60s) instead of per-user (10,000 req/60s),
        // causing 429 errors on large file uploads from SyncTray clients.
        services.PostConfigure<AuthenticationOptions>(options =>
        {
            options.DefaultAuthenticateScheme = "DotNetCloud.Policy";
        });
        services.AddAuthentication()
            .AddPolicyScheme("DotNetCloud.Policy", "DotNetCloud.Policy", options =>
            {
                options.ForwardDefaultSelector = context =>
                {
                    if (context.Request.Headers.TryGetValue("Authorization", out var auth)
                        && auth.Count > 0
                        && auth[0]?.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) == true)
                    {
                        return OpenIddict.Validation.AspNetCore.OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme;
                    }
                    return IdentityConstants.ApplicationScheme;
                };
            });

        // -----------------------------------------------------------------
        // Claims transformation
        // -----------------------------------------------------------------
        services.AddMemoryCache();
        services.AddScoped<IClaimsTransformation, DotNetCloudClaimsTransformation>();

        // -----------------------------------------------------------------
        // OIDC key rotation — background service
        // -----------------------------------------------------------------
        services.Configure<OidcKeyRotationOptions>(config.GetSection("Auth:KeyRotation"));
        services.AddHostedService<OidcKeyRotationService>();

        // -----------------------------------------------------------------
        // Authorization policies + handler
        // -----------------------------------------------------------------
        services.AddAuthorizationBuilder()
            .AddPolicy(AuthorizationPolicies.RequireAuthenticated,
                policy => policy.RequireAuthenticatedUser())
            .AddPolicy(AuthorizationPolicies.RequireAdmin,
                policy => policy
                    .RequireAuthenticatedUser()
                    .AddRequirements(new PermissionRequirement("admin")))
            .AddPolicy(AuthorizationPolicies.RequireFilesRead,
                policy => policy
                    .RequireAuthenticatedUser()
                    .AddRequirements(new PermissionRequirement("files.read")))
            .AddPolicy(AuthorizationPolicies.RequireFilesWrite,
                policy => policy
                    .RequireAuthenticatedUser()
                    .AddRequirements(new PermissionRequirement("files.write")))
            .AddPolicy(AuthorizationPolicies.RequireBookmarksRead,
                policy => policy
                    .RequireAuthenticatedUser()
                    .AddRequirements(new PermissionRequirement("bookmarks.read")))
            .AddPolicy(AuthorizationPolicies.RequireBookmarksWrite,
                policy => policy
                    .RequireAuthenticatedUser()
                    .AddRequirements(new PermissionRequirement("bookmarks.write")));

        services.AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>();

        // -----------------------------------------------------------------
        // SMTP transactional email
        // -----------------------------------------------------------------
        services.Configure<SmtpOptions>(config.GetSection(SmtpOptions.SectionName));
        services.AddScoped<ITransactionalEmailSender, SmtpEmailSender>();

        // Administrator notification emails: settings live in SystemSettings (AdminEmail:* in the
        // dotnetcloud.core module). Single-instance registrations so the 30s cache, the last-known
        // snapshot and the in-memory test/send status are shared process-wide.
        services.AddMemoryCache();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<AdminEmailSettingsProvider>();
        services.AddSingleton<IAdminEmailSettingsProvider>(sp => sp.GetRequiredService<AdminEmailSettingsProvider>());
        services.AddSingleton<IAdminEmailRuntimeSettingsProvider>(sp => sp.GetRequiredService<AdminEmailSettingsProvider>());
        services.AddSingleton<IAdminEmailRelayCounter, AdminEmailRelayCounter>();
        services.AddSingleton<IAdminEmailRecipientResolver, AdminEmailRecipientResolver>();
        services.AddSingleton<IAdminEmailTransport, SmtpAdminEmailTransport>();
        services.AddSingleton<AdminEmailTemplateRenderer>();
        services.AddSingleton<IAdminEmailTestSender, AdminEmailTestSender>();

        // -----------------------------------------------------------------
        // Domain services
        // -----------------------------------------------------------------
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IMfaService, MfaService>();
        services.AddScoped<IDeviceService, DeviceService>();
        services.AddScoped<IUserManagementService, UserManagementService>();
        services.AddScoped<IAccountCredentialInvalidator, AccountCredentialInvalidator>();
        services.AddScoped<IAdminSettingsService, AdminSettingsService>();
        services.AddScoped<IUserSettingsService, UserSettingsService>();
        services.AddScoped<IOrganizationMembershipProvisioner, OrganizationMembershipProvisioner>();

        // -----------------------------------------------------------------
        // Capability implementations
        // -----------------------------------------------------------------
        services.AddScoped<IUserDirectory, UserDirectoryService>();
        services.AddScoped<IGroupDirectory, GroupDirectoryService>();
        services.AddScoped<IGroupManager, GroupManagerService>();
        services.AddScoped<ITeamDirectory, TeamDirectoryService>();
        services.AddScoped<ITeamManager, TeamManagerService>();
        services.AddScoped<IOrganizationDirectory, OrganizationDirectoryService>();
        services.AddScoped<IUserManager, UserManagerService>();
        services.AddScoped<ICurrentUserContext, CurrentUserContextService>();
        services.AddHttpContextAccessor();

        return services;
    }

    /// <summary>
    /// Adds DotNetCloud authentication middleware to the application pipeline.
    /// </summary>
    /// <param name="app">The application builder.</param>
    /// <returns>The same <see cref="WebApplication"/> for chaining.</returns>
    /// <remarks>
    /// Must be called after <c>app.UseRouting()</c> and before endpoint mapping.
    /// The actual OAuth2/OIDC endpoint controllers/handlers are registered in Phase 0.7.
    /// </remarks>
    public static WebApplication UseDotNetCloudAuth(this WebApplication app)
    {
        app.UseAuthentication();
        app.UseAuthorization();

        return app;
    }
}
