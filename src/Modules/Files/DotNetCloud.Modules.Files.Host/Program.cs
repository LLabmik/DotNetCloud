using DotNetCloud.Core.Auth.Authorization;
using DotNetCloud.Core.Auth.Introspection;
using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Extensions;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Events;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Core.ServiceDefaults.Media;
using DotNetCloud.Core.Services;
using DotNetCloud.Modules.Files;
using DotNetCloud.Modules.Files.Data;
using DotNetCloud.Modules.Files.Host.Services;
using DotNetCloud.Modules.Files.Services;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Scalar.AspNetCore;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

// Public-link download counting keeps short-lived transfer ids per share. Without a memory cache
// the controller cannot tell a counted transfer from a forged Range request.
builder.Services.AddMemoryCache();

// Load shared config from DOTNETCLOUD_CONFIG_DIR
var configDir = Environment.GetEnvironmentVariable("DOTNETCLOUD_CONFIG_DIR");
if (!string.IsNullOrEmpty(configDir))
{
    var p = Path.Combine(configDir, "config.json");
    if (File.Exists(p))
        builder.Configuration.AddJsonFile(p, optional: true, reloadOnChange: false);
}

// Bind the endpoint the supervisor assigned: a Unix socket, a named pipe or loopback TCP.
DotNetCloud.Core.Grpc.ModuleGrpcEndpointBinding.ConfigureModuleGrpcEndpoint(builder);

// Share DataProtection keys with Core.Server so auth cookies from the proxy are valid.
var dataProtectionDir = Environment.GetEnvironmentVariable("DOTNETCLOUD_DATA_DIR");
var dpKeysPath = !string.IsNullOrWhiteSpace(dataProtectionDir)
    ? Path.Combine(dataProtectionDir, "data-protection-keys")
    : Path.Combine(builder.Environment.ContentRootPath, "data-protection-keys");
Directory.CreateDirectory(dpKeysPath);
builder.Services.AddDataProtection()
    .SetApplicationName("DotNetCloud")
    .PersistKeysToFileSystem(new DirectoryInfo(dpKeysPath));

// Register token introspection client (replaces local JWT key validation).
// Bearer tokens are validated by calling Core.Server's TokenIntrospection gRPC service.
builder.Services.AddTokenIntrospection();

// Register the gRPC-backed audit logger (SOC 2 CC4) — routes to Core.Server.
builder.Services.AddAuditLogger();

// Platform events (share expiry warnings) are raised to Core.Server, which owns notification,
// real-time and push delivery. The module does not deliver notifications itself.
builder.Services.AddPlatformEventPublisher();

// Real-time search indexing bridge — forwards SearchIndexRequestEvent to Core.Server.
builder.Services.AddSearchIndexBridge();

// Authentication: supports both cookie (browser/Blazor) and introspection (desktop/mobile).
// A policy scheme automatically routes to the correct handler based on the request.
// The introspection handler validates bearer tokens by calling Core.Server's
// TokenIntrospection gRPC service — no local signing keys needed.
builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = "DotNetCloud.Module";
        options.DefaultAuthenticateScheme = "DotNetCloud.Module";
        options.DefaultChallengeScheme = "DotNetCloud.Module";
    })
    .AddCookie("Identity.Application", options =>
    {
        options.Cookie.Name = ".AspNetCore.Identity.Application";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.IsEssential = true;
        options.ExpireTimeSpan = TimeSpan.FromHours(24);
        options.SlidingExpiration = true;

        // Skip Identity user-store lookup — the cookie was already validated
        // by Core.Server. Just accept the decrypted principal as-is.
        options.Events.OnValidatePrincipal = static context =>
        {
            if (context.Principal?.Identity?.IsAuthenticated == true)
                return Task.CompletedTask;
            context.RejectPrincipal();
            return Task.CompletedTask;
        };

        // Return 401 for API requests instead of redirecting to login.
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    })
    .AddIntrospection(IntrospectionAuthenticationExtensions.SchemeName)
    .AddPolicyScheme("DotNetCloud.Module", "DotNetCloud.Module", options =>
    {
        // Route to introspection handler for requests with Authorization: Bearer header
        // (desktop/mobile clients). Route to Cookie handler for browser/Blazor requests.
        options.ForwardDefaultSelector = context =>
        {
            if (context.Request.Headers.TryGetValue("Authorization", out var auth)
                && auth.Count > 0
                && auth[0]?.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) == true)
            {
                return IntrospectionAuthenticationExtensions.SchemeName;
            }
            return "Identity.Application";
        };
    });

builder.Services.AddAuthorization(options => AuthorizationPolicies.Configure(options));
builder.Services.AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>();

// --- Services ---

// Register the Files module as a singleton for lifecycle management
builder.Services.AddSingleton<FilesModule>();

// Register EF Core with the configured database provider (no in-memory fallback)
var connectionString = builder.Configuration["connectionString"]
    ?? builder.Configuration.GetConnectionString("DefaultConnection");
var dbProvider = builder.Configuration["databaseProvider"]
    ?? builder.Configuration["database:provider"];

if (string.IsNullOrEmpty(connectionString) || string.IsNullOrEmpty(dbProvider))
{
    throw new InvalidOperationException(
        "The Files module requires a database connection string and provider. " +
        "These are provided via config.json (DOTNETCLOUD_CONFIG_DIR) when launched by the core server.");
}

var provider = ResolveDatabaseProvider(dbProvider);

builder.Services.AddDbContext<FilesDbContext>(options =>
    DbResiliencePolicy.Configure(
        options,
        provider,
        connectionString,
        provider == DatabaseProvider.SqlServer ? "DotNetCloud.Modules.Files.Data.SqlServer" : null));

// Register a read-only CoreDbContext for querying identity tables (dbo.Groups)
// directly from the Files module, avoiding gRPC round-trips for group validation.
builder.Services.AddDbContext<CoreDbContext>(options =>
{
    DbResiliencePolicy.Configure(options, provider, connectionString);
}, ServiceLifetime.Transient);
builder.Services.AddCoreDbContextFactory(connectionString, provider);

// Read the admin-editable settings (core SystemSettings) so CollaboraOptions can be overridden by
// the /admin/collabora page instead of only by config.json/env.
builder.Services.AddScoped<IAdminSettingsService, AdminSettingsService>();

builder.Services.AddSingleton<ITableNamingStrategy>(string.Equals(dbProvider, "PostgreSql", StringComparison.OrdinalIgnoreCase)
    ? new PostgreSqlNamingStrategy()
    : new SqlServerNamingStrategy());

// Files module business logic services
builder.Services.AddFilesServices(builder.Configuration);

// Availability for module-owned Files nodes (missing/disabled/missing handler state) in API responses.
builder.Services.AddScoped<
    DotNetCloud.Core.Modules.FileHandlers.IModuleFileAvailabilityResolver,
    DotNetCloud.Modules.Files.Data.Services.FilesInstalledModuleFileAvailabilityResolver>();

// Share-expiry warnings are raised as platform events for the core to deliver. This host owns the
// shares, so it — and only it — runs the sweep.
builder.Services.AddShareExpiryNotifications();

// Team directory capability over gRPC (short-lived cache) — lets share/read services
// resolve a caller's team membership from Core.Server without a round trip per access query.
builder.Services.AddGrpcTeamDirectory();

// Account erasure (F12): the core calls EraseUserData on this host when a user is deleted.
builder.Services.AddModuleUserErasureHandler<FilesUserErasureHandler>();

// Media metadata extractors (EXIF for photos, tag readers for audio/video)
builder.Services.AddMediaMetadataExtractors();

// File storage engine (local filesystem, configurable base path)
var storagePath = builder.Configuration.GetValue<string>("Files:StoragePath");
if (string.IsNullOrWhiteSpace(storagePath))
{
    var dataDir = Environment.GetEnvironmentVariable("DOTNETCLOUD_DATA_DIR");
    storagePath = !string.IsNullOrWhiteSpace(dataDir)
        ? Path.Combine(dataDir, "storage")
        : Path.Combine(builder.Environment.ContentRootPath, "storage");
}
builder.Services.AddSingleton<IFileStorageEngine>(sp =>
    new LocalFileStorageEngine(storagePath, sp.GetRequiredService<ILogger<LocalFileStorageEngine>>()));

// Upload/temp scratch directory. When the module runs under a data directory (normal deployment,
// where the supervisor sets DOTNETCLOUD_DATA_DIR) keep scratch files there so the temp cleaner owns
// the directory it sweeps. Without one — dev boxes, tests — FileUploadOptions.TmpPath stays unset
// and the OS temp directory is used, which is what every caller already falls back to. The cleaner
// never chmods the shared OS temp root and never treats it as its own directory.
var tmpDataDir = Environment.GetEnvironmentVariable("DOTNETCLOUD_DATA_DIR");
if (!string.IsNullOrWhiteSpace(tmpDataDir))
{
    var uploadTmpPath = Path.Combine(tmpDataDir, "tmp");
    Directory.CreateDirectory(uploadTmpPath);
    if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
    {
        File.SetUnixFileMode(uploadTmpPath,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    builder.Services.PostConfigure<DotNetCloud.Modules.Files.Options.FileUploadOptions>(
        o => o.TmpPath = uploadTmpPath);
}

// In-process event bus for standalone operation
builder.Services.AddSingleton<IEventBus, InProcessEventBus>();

// Request decompression — handles gzip-compressed chunk upload bodies from
// desktop/mobile clients that use Content-Encoding: gzip on chunk PUT requests.
builder.Services.AddRequestDecompression();

// Rate limiting — policies referenced by [EnableRateLimiting] on this module's
// controllers. Defaults mirror Core.Server's "RateLimiting:ModuleLimits" config section
// and can be overridden from the shared config.json (DOTNETCLOUD_CONFIG_DIR). Rejections
// drain the request body so Core.Server's YARP proxy relays the real 429 (see OnRejected)
// instead of surfacing a misleading 502.
builder.Services.AddRateLimiter(limiterOptions =>
{
    limiterOptions.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    // Load module rate limits from config (same section as Core.Server)
    var rateLimitSection = builder.Configuration.GetSection("RateLimiting:ModuleLimits");

    void AddModulePolicy(string moduleName, string policyName, int defaultPermitLimit = 100)
    {
        var config = rateLimitSection.GetSection(moduleName);
        var permitLimit = config.GetValue<int?>("PermitLimit") ?? defaultPermitLimit;
        var windowSeconds = config.GetValue<int?>("WindowSeconds") ?? 60;
        var perDevice = config.GetValue<bool?>("PerDevice") ?? false;

        limiterOptions.AddPolicy(policyName, context =>
        {
            var userId = context.User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                ?? context.User?.FindFirst("sub")?.Value
                ?? "anonymous";
            var partitionKey = perDevice
                ? $"{moduleName}:{userId}:{context.Request.Headers["X-Device-Id"].FirstOrDefault() ?? "no-device"}"
                : $"{moduleName}:{userId}";

            return RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: partitionKey,
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = permitLimit,
                    Window = TimeSpan.FromSeconds(windowSeconds),
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                    QueueLimit = 0
                });
        });
    }

    AddModulePolicy("sync-changes", "module-sync-changes");
    AddModulePolicy("sync-tree", "module-sync-tree");
    AddModulePolicy("sync-reconcile", "module-sync-reconcile");
    AddModulePolicy("sync-stream", "module-sync-stream");
    AddModulePolicy("upload-initiate", "module-upload-initiate");
    // 2400 chunk PUTs / 60 s (per user) so large, fast uploads (e.g. 16 GB = ~4100 chunks)
    // aren't rejected mid-flight. Kept overridable via RateLimiting:ModuleLimits:upload-chunks.
    AddModulePolicy("upload-chunks", "module-upload-chunks", defaultPermitLimit: 2400);
    AddModulePolicy("download", "module-download");

    // When a request is rejected, drain its body before responding with 429. If the module
    // responds without consuming the request body, Kestrel resets the HTTP/2 request stream
    // mid-body; Core.Server's YARP proxy then sees a stream reset and reports a misleading
    // 502 instead of relaying this 429. Chunk PUT bodies are small (<= 4 MB), so discarding
    // them on rejection is cheap and lets the proxy relay the real status to the client.
    limiterOptions.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        try
        {
            await context.HttpContext.Request.Body.CopyToAsync(Stream.Null, cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }

        context.HttpContext.Response.ContentType = "application/json";
        await context.HttpContext.Response.WriteAsJsonAsync(new
        {
            error = new
            {
                code = "RATE_LIMIT_EXCEEDED",
                message = "Too many requests. Please retry shortly."
            }
        }, cancellationToken);
    };
});

// gRPC
// Upload chunks carry up to 16 MB of content per protobuf message (client CDC max) plus envelope
// overhead; the framework default of 4 MB rejects them with ResourceExhausted.
builder.Services.AddGrpc(options =>
{
    options.MaxReceiveMessageSize = GrpcMessageLimits.MaxMessageSize;
    options.MaxSendMessageSize = GrpcMessageLimits.MaxMessageSize;
    options.Interceptors.Add<DotNetCloud.Core.Grpc.ModulePeerAuthenticationInterceptor>();
});

// REST API controllers
builder.Services.AddControllers(options =>
{
    options.Filters.Add<DotNetCloud.Modules.Files.Filters.DeviceIdentityFilter>();
});

// Health checks
builder.Services.AddHealthChecks()
    .AddCheck<FilesHealthCheck>("files_module");

// OpenAPI document generation
builder.Services.AddOpenApi("v1", options =>
{
    options.AddDocumentTransformer((document, context, ct) =>
    {
        document.Info.Title = "DotNetCloud Files API";
        document.Info.Version = "1.0.0";
        document.Info.Description = "Files module REST API — upload, download, share, version, and manage files and folders.";
        return Task.CompletedTask;
    });
});

var app = builder.Build();

// Adopt the core-signed end-user assertion before anything can call back into the core.
app.UseModuleUserAssertion();

// Show full exception details for debugging only. In production this would hand server paths and
// stack traces to every caller that hits an unexpected error.
if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}

// --- Middleware ---

// Map gRPC services
app.MapGrpcService<FilesGrpcService>();
app.MapGrpcService<FilesLifecycleService>();

// Request decompression — handles gzip-compressed chunk upload bodies from
// desktop/mobile clients that use Content-Encoding: gzip on chunk PUT requests.
app.UseRequestDecompression();

// Map REST API controllers
// Trust X-Forwarded-Proto from the YARP proxy so __Host- cookies work over HTTP.
app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedProto,
    KnownProxies = { System.Net.IPAddress.Loopback, System.Net.IPAddress.IPv6Loopback },
});
// Rate limiting middleware (after auth so the partition key is the authenticated user)
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.MapControllers();

// Health check endpoint
app.MapHealthChecks("/health");

// OpenAPI + Scalar interactive docs (development only)
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference(options =>
    {
        options
            .WithTitle("DotNetCloud Files API Documentation")
            .WithDefaultHttpClient(ScalarTarget.CSharp, ScalarClient.HttpClient);
    });
}

// Minimal info endpoint
app.MapGet("/", () => Results.Ok(new
{
    module = "dotnetcloud.files",
    version = "1.0.0",
    status = "running"
}));

app.Run();

// Resolves the configured database provider string into the canonical enum.
static DatabaseProvider ResolveDatabaseProvider(string? configured) =>
    DatabaseProviderConfiguration.TryParseConfiguredProvider(configured ?? string.Empty, out var provider)
        ? provider
        : throw new InvalidOperationException($"Unsupported database provider '{configured}'.");

/// <summary>
/// Public Program type for integration testing via <c>WebApplicationFactory&lt;Program&gt;</c>.
/// </summary>
public partial class Program;
