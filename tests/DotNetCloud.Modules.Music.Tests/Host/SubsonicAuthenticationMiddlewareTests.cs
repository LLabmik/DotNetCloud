using System.Security.Claims;
using System.Text;
using DotNetCloud.Core.Grpc.Subsonic;
using DotNetCloud.Modules.Music.Host.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCloud.Modules.Music.Tests.Host;

/// <summary>
/// Tests for the middleware that authenticates Subsonic clients from the query string before the
/// controller runs. This is the gate that keeps <c>/rest</c> from being anonymous.
/// </summary>
[TestClass]
public sealed class SubsonicAuthenticationMiddlewareTests
{
    [TestMethod]
    public async Task NoCredential_OnDataPath_Returns401()
    {
        var verifier = new CapturingVerifier();

        var (context, nextCalled) = await InvokeAsync("/rest/getArtists?f=json", verifier);

        Assert.AreEqual(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.IsFalse(nextCalled);
    }

    [TestMethod]
    public async Task ValidPlaintext_SetsPrincipalAndCallsNext()
    {
        var verifier = new CapturingVerifier { Result = true };

        var (context, nextCalled) = await InvokeAsync("/rest/getArtists?u=ben&p=secret", verifier);

        Assert.IsTrue(nextCalled);
        Assert.AreEqual("secret", verifier.LastPassword);
        Assert.AreEqual(verifier.UserId.ToString(),
            context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value);
    }

    [TestMethod]
    public async Task EncPrefixedPassword_IsHexDecoded()
    {
        var verifier = new CapturingVerifier();
        var encoded = Convert.ToHexStringLower(Encoding.UTF8.GetBytes("secret"));

        var (_, nextCalled) = await InvokeAsync($"/rest/getArtists?u=ben&p=enc:{encoded}", verifier);

        Assert.IsTrue(nextCalled);
        Assert.AreEqual("secret", verifier.LastPassword);
    }

    [TestMethod]
    public async Task TokenAuth_PassesTokenAndSalt()
    {
        var verifier = new CapturingVerifier();

        var (_, nextCalled) = await InvokeAsync("/rest/getArtists?u=ben&t=abc&s=salt", verifier);

        Assert.IsTrue(nextCalled);
        Assert.AreEqual("abc", verifier.LastToken);
        Assert.AreEqual("salt", verifier.LastSalt);
    }

    [TestMethod]
    public async Task InvalidCredential_Returns401()
    {
        var verifier = new CapturingVerifier { Result = false };

        var (context, nextCalled) = await InvokeAsync("/rest/getArtists?u=ben&p=bad", verifier);

        Assert.AreEqual(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.IsFalse(nextCalled);
    }

    [TestMethod]
    public async Task PublicPing_WithoutCredential_CallsNext()
    {
        var verifier = new CapturingVerifier();

        var (_, nextCalled) = await InvokeAsync("/rest/ping", verifier);

        Assert.IsTrue(nextCalled);
        Assert.IsNull(verifier.LastUsername);
    }

    private static async Task<(HttpContext Context, bool NextCalled)> InvokeAsync(
        string pathAndQuery,
        CapturingVerifier verifier)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ISubsonicCredentialVerifier>(verifier);
        using var provider = services.BuildServiceProvider();

        var uri = new Uri("https://localhost" + pathAndQuery);
        var context = new DefaultHttpContext { RequestServices = provider };
        context.Request.Method = "GET";
        context.Request.Path = uri.AbsolutePath;
        context.Request.QueryString = new QueryString(uri.Query);
        context.Response.Body = new MemoryStream();

        var nextCalled = false;
        var app = new ApplicationBuilder(provider);
        app.UseSubsonicAuthentication();
        app.Run(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await app.Build()(context);
        return (context, nextCalled);
    }

    private sealed class CapturingVerifier : ISubsonicCredentialVerifier
    {
        public bool Result { get; set; } = true;

        public Guid UserId { get; } = Guid.CreateVersion7();

        public string? LastUsername { get; private set; }

        public string? LastPassword { get; private set; }

        public string? LastToken { get; private set; }

        public string? LastSalt { get; private set; }

        public Task<SubsonicCredentialVerification> VerifyAsync(
            string username,
            string? password,
            string? token,
            string? salt,
            CancellationToken cancellationToken = default)
        {
            LastUsername = username;
            LastPassword = password;
            LastToken = token;
            LastSalt = salt;

            return Task.FromResult(Result
                ? new SubsonicCredentialVerification(true, UserId, null)
                : SubsonicCredentialVerification.Failed("Invalid username or password."));
        }
    }
}
