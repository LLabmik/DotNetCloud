using DotNetCloud.Core.Auth.Configuration;
using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Core.Auth.Tests.Services;

/// <summary>
/// Tests for <see cref="AdminEmailRecipientResolver"/>.
/// </summary>
[TestClass]
public class AdminEmailRecipientResolverTests
{
    private Mock<UserManager<ApplicationUser>> _userManager = null!;
    private StubRuntimeSettingsProvider _settings = null!;
    private AdminEmailRecipientResolver _resolver = null!;

    [TestInitialize]
    public void Setup()
    {
        _userManager = new Mock<UserManager<ApplicationUser>>(
            Mock.Of<IUserStore<ApplicationUser>>(), null, null, null, null, null, null, null, null);
        _settings = new StubRuntimeSettingsProvider();

        var services = new ServiceCollection();
        services.AddScoped(_ => _userManager.Object);
        var provider = services.BuildServiceProvider();

        _resolver = new AdminEmailRecipientResolver(
            provider.GetRequiredService<IServiceScopeFactory>(),
            _settings,
            NullLogger<AdminEmailRecipientResolver>.Instance);
    }

    [TestMethod]
    public async Task ResolveAsync_FiltersInactiveAndNoEmail_IncludesUnconfirmed_DedupesExtraRecipients()
    {
        var active = new ApplicationUser
        {
            Id = Guid.CreateVersion7(),
            UserName = "admin1",
            DisplayName = "Admin",
            Email = "Admin1@Example.com",
            IsActive = true,
            EmailConfirmed = false,
        };
        var inactive = new ApplicationUser
        {
            Id = Guid.CreateVersion7(),
            UserName = "admin2",
            DisplayName = "Admin",
            Email = "inactive@example.com",
            IsActive = false,
        };
        var noEmail = new ApplicationUser
        {
            Id = Guid.CreateVersion7(),
            UserName = "admin3",
            DisplayName = "Admin",
            Email = null,
            IsActive = true,
        };

        _userManager
            .Setup(m => m.GetUsersInRoleAsync(SystemRoleNames.Administrator))
            .ReturnsAsync([active, inactive, noEmail]);
        _settings.Current = new AdminEmailRuntimeSettings
        {
            ExtraRecipients = ["admin1@example.com", "help@example.com"],
        };

        var recipients = await _resolver.ResolveAsync();

        Assert.AreEqual(2, recipients.Count);
        Assert.AreEqual("Admin1@Example.com", recipients[0].Email);
        Assert.AreEqual(active.Id, recipients[0].UserId);
        Assert.AreEqual("help@example.com", recipients[1].Email);
        Assert.IsNull(recipients[1].UserId);
    }

    [TestMethod]
    public async Task ResolveAsync_WhenDatabaseReadThrows_UsesLastResolvedList()
    {
        var active = new ApplicationUser
        {
            Id = Guid.CreateVersion7(),
            UserName = "admin1",
            DisplayName = "Admin",
            Email = "admin1@example.com",
            IsActive = true,
        };

        _userManager
            .Setup(m => m.GetUsersInRoleAsync(SystemRoleNames.Administrator))
            .ReturnsAsync([active]);
        var first = await _resolver.ResolveAsync();

        _userManager
            .Setup(m => m.GetUsersInRoleAsync(SystemRoleNames.Administrator))
            .ThrowsAsync(new InvalidOperationException("database unavailable"));
        var second = await _resolver.ResolveAsync();

        Assert.AreEqual(1, first.Count);
        Assert.AreEqual(first[0].Email, second[0].Email);
    }

    [TestMethod]
    public async Task ResolveAsync_WhenDatabaseReadThrowsWithNoCache_ReturnsEmpty()
    {
        _userManager
            .Setup(m => m.GetUsersInRoleAsync(SystemRoleNames.Administrator))
            .ThrowsAsync(new InvalidOperationException("database unavailable"));

        var recipients = await _resolver.ResolveAsync();

        Assert.AreEqual(0, recipients.Count);
    }

    private sealed class StubRuntimeSettingsProvider : IAdminEmailRuntimeSettingsProvider
    {
        public AdminEmailRuntimeSettings Current { get; set; } = new();

        public Task<AdminEmailRuntimeSettings> GetRuntimeAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);
    }
}
