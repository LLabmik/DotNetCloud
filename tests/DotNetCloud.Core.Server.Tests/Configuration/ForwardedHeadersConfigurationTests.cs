using System.Net;
using DotNetCloud.Core.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DotNetCloud.Core.Server.Tests.Configuration;

/// <summary>
/// Tests for configuring trusted reverse-proxy addresses on the forwarded-headers middleware.
/// </summary>
[TestClass]
public class ForwardedHeadersConfigurationTests
{
    [TestMethod]
    public void ApplyConfiguredKnownProxies_ValidEntry_AddsProxy()
    {
        var options = new ForwardedHeadersOptions();

        Program.ApplyConfiguredKnownProxies(options, [" 192.0.2.10 "]);

        Assert.IsTrue(options.KnownProxies.Contains(IPAddress.Parse("192.0.2.10")));
    }

    [TestMethod]
    public void ApplyConfiguredKnownProxies_DuplicateEntry_AddsOnce()
    {
        var options = new ForwardedHeadersOptions();

        Program.ApplyConfiguredKnownProxies(options, ["192.0.2.10", "192.0.2.10"]);

        Assert.AreEqual(1, options.KnownProxies.Count(p => p.Equals(IPAddress.Parse("192.0.2.10"))));
    }

    [TestMethod]
    public void ApplyConfiguredKnownProxies_MalformedEntries_Ignored()
    {
        var options = new ForwardedHeadersOptions();
        var initialCount = options.KnownProxies.Count;

        Program.ApplyConfiguredKnownProxies(
            options,
            [null, "", "   ", "not-an-ip", "192.0.2.999", "192.0.2.10\r\nX-Injected: 1"]);

        Assert.AreEqual(initialCount, options.KnownProxies.Count);
    }

    [TestMethod]
    public async Task ForwardedHeadersMiddleware_TrustedProxy_AppliesClientIpAndScheme()
    {
        var proxyAddress = IPAddress.Parse("192.0.2.10");
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = 2
        };
        Program.ApplyConfiguredKnownProxies(options, [proxyAddress.ToString()]);

        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = proxyAddress;
        context.Request.Scheme = "http";
        context.Request.Headers["X-Forwarded-For"] = "203.0.113.9";
        context.Request.Headers["X-Forwarded-Proto"] = "https";

        var middleware = new ForwardedHeadersMiddleware(
            _ => Task.CompletedTask,
            NullLoggerFactory.Instance,
            Options.Create(options));

        await middleware.Invoke(context);

        Assert.AreEqual(IPAddress.Parse("203.0.113.9"), context.Connection.RemoteIpAddress);
        Assert.AreEqual("https", context.Request.Scheme);
    }

    [TestMethod]
    public async Task ForwardedHeadersMiddleware_UntrustedSource_IgnoresSpoofedHeaders()
    {
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = 2
        };
        Program.ApplyConfiguredKnownProxies(options, ["192.0.2.10"]);

        var untrustedAddress = IPAddress.Parse("198.51.100.5");
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = untrustedAddress;
        context.Request.Scheme = "http";
        context.Request.Headers["X-Forwarded-For"] = "203.0.113.9";
        context.Request.Headers["X-Forwarded-Proto"] = "https";

        var middleware = new ForwardedHeadersMiddleware(
            _ => Task.CompletedTask,
            NullLoggerFactory.Instance,
            Options.Create(options));

        await middleware.Invoke(context);

        Assert.AreEqual(untrustedAddress, context.Connection.RemoteIpAddress);
        Assert.AreEqual("http", context.Request.Scheme);
    }
}
