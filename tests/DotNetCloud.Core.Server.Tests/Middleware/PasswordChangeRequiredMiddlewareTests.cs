using System.Security.Claims;
using DotNetCloud.Core.Auth.Security;
using DotNetCloud.Core.Server.Middleware;
using Microsoft.AspNetCore.Http;

namespace DotNetCloud.Core.Server.Tests.Middleware;

/// <summary>
/// Tests for <see cref="PasswordChangeRequiredMiddleware"/>: a pending password change must not be
/// bypassable by calling the API or an OIDC endpoint directly.
/// </summary>
[TestClass]
public sealed class PasswordChangeRequiredMiddlewareTests
{
    private static DefaultHttpContext CreateContext(string path, bool passwordChangeRequired)
    {
        var context = new DefaultHttpContext
        {
            Response = { Body = new MemoryStream() },
        };
        context.Request.Path = path;

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, Guid.CreateVersion7().ToString()),
        };

        if (passwordChangeRequired)
        {
            claims.Add(new Claim(DotNetCloudClaimsTransformation.PasswordChangeRequiredClaim, "1"));
        }

        context.User = new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType: "Test"));
        return context;
    }

    private static (PasswordChangeRequiredMiddleware Middleware, Func<bool> NextCalled) CreateMiddleware()
    {
        var called = false;
        var middleware = new PasswordChangeRequiredMiddleware(_ =>
        {
            called = true;
            return Task.CompletedTask;
        });

        return (middleware, () => called);
    }

    [TestMethod]
    public async Task InvokeAsync_ApiRequestWithFlag_Returns403AndDoesNotContinue()
    {
        var (middleware, nextCalled) = CreateMiddleware();
        var context = CreateContext("/api/v1/files", passwordChangeRequired: true);

        await middleware.InvokeAsync(context);

        Assert.AreEqual(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.IsFalse(nextCalled());
    }

    [TestMethod]
    public async Task InvokeAsync_OidcEndpointWithFlag_Returns403AndDoesNotContinue()
    {
        var (middleware, nextCalled) = CreateMiddleware();
        var context = CreateContext("/connect/token", passwordChangeRequired: true);

        await middleware.InvokeAsync(context);

        Assert.AreEqual(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.IsFalse(nextCalled());
    }

    [TestMethod]
    public async Task InvokeAsync_PageRequestWithFlag_RedirectsToChangePassword()
    {
        var (middleware, nextCalled) = CreateMiddleware();
        var context = CreateContext("/files", passwordChangeRequired: true);

        await middleware.InvokeAsync(context);

        Assert.AreEqual(StatusCodes.Status302Found, context.Response.StatusCode);
        Assert.IsTrue(context.Response.Headers.Location.ToString()
            .StartsWith("/auth/change-password", StringComparison.Ordinal));
        Assert.IsFalse(nextCalled());
    }

    [TestMethod]
    public async Task InvokeAsync_ApiRequestWithoutFlag_Continues()
    {
        var (middleware, nextCalled) = CreateMiddleware();
        var context = CreateContext("/api/v1/files", passwordChangeRequired: false);

        await middleware.InvokeAsync(context);

        Assert.IsTrue(nextCalled());
    }
}
