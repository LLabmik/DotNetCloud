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
/// The policy value is cached for 30 seconds so an administrator's change applies almost
/// immediately without a database read on every request. API, OpenIddict, static asset and
/// MFA setup paths stay reachable so the enrollment page can render and complete.
/// </remarks>
public sealed class MfaSetupRequiredMiddleware
{
    private const string PolicyCacheKey = "dotnetcloud.core.MfaRequiredForAllUsers";
    private static readonly TimeSpan PolicyCacheDuration = TimeSpan.FromSeconds(30);

    // Path prefixes that remain accessible while MFA enrollment is required.
    // Includes the enrollment/verification pages, auth endpoints, API endpoints used by the
    // enrollment UI, OpenIddict, and the static assets needed to render the setup page.
    private static readonly HashSet<string> AllowedPathPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "/auth/mfa-setup",
        "/auth/mfa-verify",
        "/auth/change-password",
        "/auth/login",
        "/auth/logout",
        "/auth/session/",
        "/api/",
        "/connect/",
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

            if (!IsPathAllowed(path) && await IsPolicyEnabledAsync(adminSettings, cache))
            {
                var user = await userManager.GetUserAsync(context.User);
                if (user is not null && !await userManager.GetTwoFactorEnabledAsync(user))
                {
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
    /// Reads the <c>MfaRequiredForAllUsers</c> setting, caching the result for a short window.
    /// </summary>
    private static async Task<bool> IsPolicyEnabledAsync(IAdminSettingsService adminSettings, IMemoryCache cache)
    {
        if (cache.TryGetValue(PolicyCacheKey, out bool cached))
        {
            return cached;
        }

        var setting = await adminSettings.GetSettingAsync(
            SystemSettingKeys.CoreModule, SystemSettingKeys.MfaRequiredForAllUsers);
        var enabled = setting?.Value == "true";

        cache.Set(PolicyCacheKey, enabled, PolicyCacheDuration);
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
