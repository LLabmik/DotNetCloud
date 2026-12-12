using System.Security.Claims;
using System.Text;
using DotNetCloud.Core.Grpc.Subsonic;

namespace DotNetCloud.Modules.Music.Host.Services;

/// <summary>
/// Authenticates Subsonic clients on <c>/rest/**</c> before the controller runs.
/// </summary>
/// <remarks>
/// <para>
/// Subsonic sends credentials in the query string, not a cookie or bearer token, so the normal
/// Identity schemes cannot authenticate it. This middleware reads <c>u=</c> plus either
/// <c>p=</c> (plaintext or <c>enc:</c> hex) or <c>t=</c>/<c>s=</c> (MD5 token), asks the core to
/// verify them against the user's app password, and populates <see cref="HttpContext.User"/> so
/// the existing controller code works unchanged.
/// </para>
/// <para>
/// The proxy in front of this host is deliberately anonymous for <c>/rest</c>; every request that
/// is not one of the three public handshake endpoints is rejected here. Failures return the
/// Subsonic error envelope so clients show "wrong username or password" rather than a generic error.
/// </para>
/// </remarks>
public static class SubsonicAuthenticationMiddleware
{
    private static readonly HashSet<string> AnonymousPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "/rest/ping",
        "/rest/ping.view",
        "/rest/getLicense",
        "/rest/getLicense.view",
        "/rest/getOpenSubsonicExtensions",
        "/rest/getOpenSubsonicExtensions.view",
    };

    /// <summary>
    /// Adds the Subsonic credential middleware. Call it after <c>UseAuthentication</c>.
    /// </summary>
    /// <param name="app">The application builder.</param>
    /// <returns>The application builder.</returns>
    public static IApplicationBuilder UseSubsonicAuthentication(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        return app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments("/rest", StringComparison.OrdinalIgnoreCase))
            {
                await next();
                return;
            }

            // A browser session (through the core's assertion) already proved who the user is.
            if (context.User?.Identity?.IsAuthenticated == true)
            {
                await next();
                return;
            }

            if (AnonymousPaths.Contains(context.Request.Path.Value ?? string.Empty))
            {
                await next();
                return;
            }

            var query = context.Request.Query;
            var username = query["u"].FirstOrDefault();
            var password = query["p"].FirstOrDefault();
            var token = query["t"].FirstOrDefault();
            var salt = query["s"].FirstOrDefault();

            if (!string.IsNullOrEmpty(password)
                && password.StartsWith("enc:", StringComparison.OrdinalIgnoreCase))
            {
                password = TryDecodeHex(password[4..]);
            }

            var hasPlaintext = !string.IsNullOrEmpty(password);
            var hasToken = !string.IsNullOrEmpty(token) && !string.IsNullOrEmpty(salt);

            if (string.IsNullOrWhiteSpace(username) || (!hasPlaintext && !hasToken))
            {
                await WriteUnauthorizedAsync(context);
                return;
            }

            var verifier = context.RequestServices.GetRequiredService<ISubsonicCredentialVerifier>();
            var result = await verifier.VerifyAsync(username, password, token, salt, context.RequestAborted);

            if (!result.Success)
            {
                await WriteUnauthorizedAsync(context);
                return;
            }

            context.User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, result.UserId.ToString()),
                    new Claim("sub", result.UserId.ToString()),
                ],
                authenticationType: "SubsonicCredential"));

            await next();
        });
    }

    private static string? TryDecodeHex(string hex)
    {
        if (hex.Length == 0 || hex.Length % 2 != 0)
        {
            return null;
        }

        try
        {
            return Encoding.UTF8.GetString(Convert.FromHexString(hex));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static async Task WriteUnauthorizedAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;

        var format = context.Request.Query["f"].FirstOrDefault();
        if (string.Equals(format, "json", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.ContentType = "application/json; charset=utf-8";
            await context.Response.WriteAsync(
                "{\"subsonic-response\":{\"status\":\"failed\",\"version\":\"1.16.1\",\"error\":{\"code\":40,\"message\":\"Wrong username or password\"}}}");
            return;
        }

        context.Response.ContentType = "application/xml; charset=utf-8";
        await context.Response.WriteAsync(
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?><subsonic-response status=\"failed\" version=\"1.16.1\" xmlns=\"http://subsonic.org/restapi\"><error code=\"40\" message=\"Wrong username or password\"/></subsonic-response>");
    }
}
