using DotNetCloud.Core.Auth.Security;

namespace DotNetCloud.Core.Server.Middleware;

/// <summary>
/// Middleware that enforces a pending password change. API and OIDC endpoints are refused and
/// page requests are redirected until the user changes it.
/// </summary>
public sealed class PasswordChangeRequiredMiddleware
{
    private readonly RequestDelegate _next;

    // Paths that still work while a password change is pending: the change-password flow itself
    // plus the static assets needed to render it.
    private static readonly HashSet<string> AllowedPathPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "/auth/change-password",
        "/auth/logout",
        "/auth/session/change-password",
        "/css/",
        "/js/",
        "/_framework/",
        "/_content/",
        "/favicon.ico",
        "/health",
        "/metrics",
    };

    // API and OIDC endpoints are refused outright (not redirected) while the password is pending.
    // Letting them through would hand out tokens and API access for the temporary password.
    private static readonly string[] BlockedPathPrefixes = ["/api/", "/connect/"];

    /// <summary>
    /// Initializes a new instance of the <see cref="PasswordChangeRequiredMiddleware"/> class.
    /// </summary>
    /// <param name="next">The next middleware in the pipeline.</param>
    public PasswordChangeRequiredMiddleware(RequestDelegate next)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
    }

    /// <summary>
    /// Invokes the middleware.
    /// </summary>
    /// <param name="context">The HTTP context.</param>
    /// <returns>A task representing the middleware execution.</returns>
    public async Task InvokeAsync(HttpContext context)
    {
        // The claim is added by DotNetCloudClaimsTransformation from the user row, so this
        // middleware does not need a database round-trip on every request.
        if (context.User.Identity?.IsAuthenticated == true
            && context.User.HasClaim(DotNetCloudClaimsTransformation.PasswordChangeRequiredClaim, "1"))
        {
            var path = context.Request.Path.Value ?? string.Empty;

            if (IsBlocked(path))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new
                {
                    success = false,
                    error = new
                    {
                        code = "PASSWORD_CHANGE_REQUIRED",
                        message = "Change your password before using the API."
                    }
                });
                return;
            }

            if (!IsPathAllowed(path))
            {
                // Preserve the original return URL through the redirect chain
                var returnUrl = Uri.EscapeDataString(
                    path + context.Request.QueryString.ToUriComponent());
                context.Response.Redirect($"/auth/change-password?returnUrl={returnUrl}");
                return;
            }
        }

        await _next(context);
    }

    private static bool IsBlocked(string path)
    {
        foreach (var prefix in BlockedPathPrefixes)
        {
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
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
