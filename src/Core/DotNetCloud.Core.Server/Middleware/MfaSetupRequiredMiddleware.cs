using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Constants;
using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Caching.Memory;

namespace DotNetCloud.Core.Server.Middleware;

/// <summary>
/// Middleware that enforces the administrator's "TOTP required for all users" policy
/// (<see cref="SystemSettingKeys.MfaRequiredForAllUsers"/>).
/// </summary>
/// <remarks>
/// When the policy is enabled, an authenticated user who has not enabled two-factor
/// authentication is redirected to <c>/auth/mfa-setup</c> on every page request — not just
/// after login — so the policy cannot be bypassed by navigating to a URL directly.
/// API and OpenIddict requests are refused with <c>403</c> instead of redirected, so an
/// un-enrolled session cannot be used to call the API or mint tokens.
/// The policy values are cached for 30 seconds so an administrator's change applies almost
/// immediately without a database read on every request. Static assets and the MFA setup
/// paths stay reachable so the enrollment page can render and complete.
/// </remarks>
public sealed class MfaSetupRequiredMiddleware
{
    private const string PolicyCacheKey = "dotnetcloud.core.MfaRequiredForAllUsers";
    private const string AdminPolicyCacheKey = "dotnetcloud.core.AdminMfaRequired";
    private static readonly TimeSpan PolicyCacheDuration = TimeSpan.FromSeconds(30);

    // Path prefixes that remain accessible while MFA enrollment is required.
    // The enrollment pages, the session endpoints they post to, the enrollment API, and the
    // static assets needed to render the setup page. Everything else — including /api/ and
    // /connect/ — is refused until enrollment completes.
    private static readonly HashSet<string> AllowedPathPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "/auth/mfa-setup",
        "/auth/mfa-verify",
        "/auth/change-password",
        "/auth/login",
        "/auth/logout",
        "/auth/session/",
        "/api/v1/core/auth/mfa",
        "/api/v1/core/auth/logout",
        "/css/",
        "/js/",
        "/lib/",
        "/fonts/",
        "/images/",
        "/sounds/",
        "/_framework/",
        "/_content/",
        "/_blazor",
        "/favicon.ico",
        "/favicon-32x32.png",
        "/apple-touch-icon.png",
        "/logo.png",
        "/DotNetCloud.Core.Server.styles.css",
        "/DotNetCloud.UI.Web.Client.styles.css",
        "/health",
        "/metrics",
    };

    private readonly RequestDelegate _next;

    /// <summary>
    /// Initializes a new instance of the <see cref="MfaSetupRequiredMiddleware"/> class.
    /// </summary>
    /// <param name="next">The next middleware in the pipeline.</param>
    public MfaSetupRequiredMiddleware(RequestDelegate next)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
    }

    /// <summary>
    /// Invokes the middleware.
    /// </summary>
    /// <param name="context">The HTTP context.</param>
    /// <param name="userManager">The ASP.NET Core Identity user manager.</param>
    /// <param name="adminSettings">Provides access to the persisted system settings.</param>
    /// <param name="cache">Caches the policy value between requests.</param>
    /// <returns>A task representing the middleware execution.</returns>
    public async Task InvokeAsync(
        HttpContext context,
        UserManager<ApplicationUser> userManager,
        IAdminSettingsService adminSettings,
        IMemoryCache cache)
    {
        if (context.User.Identity?.IsAuthenticated == true)
        {
            var path = context.Request.Path.Value ?? string.Empty;

            if (!IsPathAllowed(path))
            {
                var user = await userManager.GetUserAsync(context.User);
                if (user is not null && await RequiresEnrollmentAsync(user, userManager, adminSettings, cache))
                {
                    // API and token-endpoint callers must not be handed an HTML redirect: they
                    // get a hard refusal so the un-enrolled session cannot be used at all.
                    if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) ||
                        path.StartsWith("/connect/", StringComparison.OrdinalIgnoreCase))
                    {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        context.Response.ContentType = "application/json";
                        await context.Response.WriteAsync(
                            "{\"success\":false,\"error\":{\"code\":\"MFA_SETUP_REQUIRED\"," +
                            "\"message\":\"Complete two-factor authentication enrollment before using this endpoint.\"}}");
                        return;
                    }

                    // Preserve the original return URL so enrollment continues to the page the
                    // user asked for.
                    var returnUrl = Uri.EscapeDataString(
                        path + context.Request.QueryString.ToUriComponent());
                    context.Response.Redirect($"/auth/mfa-setup?returnUrl={returnUrl}");
                    return;
                }
            }
        }

        await _next(context);
    }

    /// <summary>
    /// Determines whether the user must complete TOTP enrollment: the all-users policy applies
    /// to everyone, and the admin policy applies to administrators.
    /// </summary>
    private static async Task<bool> RequiresEnrollmentAsync(
        ApplicationUser user,
        UserManager<ApplicationUser> userManager,
        IAdminSettingsService adminSettings,
        IMemoryCache cache)
    {
        if (await userManager.GetTwoFactorEnabledAsync(user))
        {
            return false;
        }

        if (await IsPolicyEnabledAsync(
                PolicyCacheKey, SystemSettingKeys.MfaRequiredForAllUsers, adminSettings, cache))
        {
            return true;
        }

        if (!await userManager.IsInRoleAsync(user, SystemRoleNames.Administrator))
        {
            return false;
        }

        return await IsPolicyEnabledAsync(
            AdminPolicyCacheKey, SystemSettingKeys.AdminMfaRequired, adminSettings, cache);
    }

    /// <summary>
    /// Reads a boolean policy setting, caching the result for a short window.
    /// </summary>
    private static async Task<bool> IsPolicyEnabledAsync(
        string cacheKey,
        string settingKey,
        IAdminSettingsService adminSettings,
        IMemoryCache cache)
    {
        if (cache.TryGetValue(cacheKey, out bool cached))
        {
            return cached;
        }

        var setting = await adminSettings.GetSettingAsync(SystemSettingKeys.CoreModule, settingKey);
        var enabled = setting?.Value == "true";

        cache.Set(cacheKey, enabled, PolicyCacheDuration);
        return enabled;
    }

    /// <summary>
    /// Determines whether the given request path is in the allowed list.
    /// </summary>
    private static bool IsPathAllowed(string path)
    {
        foreach (var prefix in AllowedPathPrefixes)
        {
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
