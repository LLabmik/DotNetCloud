using DotNetCloud.Core.Auth.Extensions;
using DotNetCloud.Core.Data.Context;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DotNetCloud.Core.Auth.Tests.Security;

/// <summary>
/// Pins the cookie hardening contract: the Identity application cookie is Secure-always unless a
/// deployment explicitly opts into <c>Security:AllowInsecureCookies</c> for a local plain-http
/// instance. A change that flips the default would silently downgrade every production cookie.
/// </summary>
[TestClass]
public sealed class CookieSecurePolicyTests
{
    [TestMethod]
    public void AddDotNetCloudAuth_AllowInsecureCookiesUnset_IdentityCookieIsAlwaysSecure()
    {
        var options = BuildCookieOptions(allowInsecureCookies: null);

        Assert.AreEqual(CookieSecurePolicy.Always, options.Cookie.SecurePolicy);
    }

    [TestMethod]
    public void AddDotNetCloudAuth_AllowInsecureCookiesFalse_IdentityCookieIsAlwaysSecure()
    {
        var options = BuildCookieOptions(allowInsecureCookies: false);

        Assert.AreEqual(CookieSecurePolicy.Always, options.Cookie.SecurePolicy);
    }

    [TestMethod]
    public void AddDotNetCloudAuth_AllowInsecureCookiesTrue_IdentityCookieFollowsRequestScheme()
    {
        var options = BuildCookieOptions(allowInsecureCookies: true);

        Assert.AreEqual(CookieSecurePolicy.SameAsRequest, options.Cookie.SecurePolicy);
    }

    private static CookieAuthenticationOptions BuildCookieOptions(bool? allowInsecureCookies)
    {
        var settings = new Dictionary<string, string?>();
        if (allowInsecureCookies is not null)
        {
            settings["Security:AllowInsecureCookies"] = allowInsecureCookies.Value ? "true" : "false";
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<CoreDbContext>(options =>
            options.UseInMemoryDatabase($"cookie-policy-{Guid.NewGuid()}"));

        services.AddDotNetCloudAuth(configuration);

        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(IdentityConstants.ApplicationScheme);
    }
}
