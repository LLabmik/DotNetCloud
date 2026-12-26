using DotNetCloud.Modules.AI.Host.Services;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotNetCloud.Modules.AI.Tests;

/// <summary>
/// Tests for <see cref="AiSettingsProvider"/> context settings resolution.
/// </summary>
[TestClass]
public class AiSettingsProviderTests
{
    [TestMethod]
    public async Task GetContextWindowTokens_NoSetting_ReturnsDefault()
    {
        var provider = CreateProvider(new InMemoryDncModuleApi());

        var value = await provider.GetContextWindowTokensAsync();

        Assert.AreEqual(AiContextDefaults.ContextWindowTokens, value);
    }

    [TestMethod]
    public async Task GetContextWindowTokens_SettingFromPlane_OverridesDefault()
    {
        var api = new InMemoryDncModuleApi();
        await api.SetSettingAsync("ContextWindowTokens", "8192");
        var provider = CreateProvider(api);

        var value = await provider.GetContextWindowTokensAsync();

        Assert.AreEqual(8192, value);
    }

    [TestMethod]
    public async Task GetHighWaterTokens_InvalidSetting_ReturnsDefault()
    {
        var api = new InMemoryDncModuleApi();
        await api.SetSettingAsync("HighWaterTokens", "not-an-int");
        var provider = CreateProvider(api);

        var value = await provider.GetHighWaterTokensAsync();

        Assert.AreEqual(AiContextDefaults.HighWaterTokens, value);
    }

    [TestMethod]
    public async Task GetHighWaterTokens_ConfigurationFallback_IsUsed()
    {
        var provider = CreateProvider(new InMemoryDncModuleApi(), new Dictionary<string, string?>
        {
            ["AI:Context:HighWaterTokens"] = "40000"
        });

        var value = await provider.GetHighWaterTokensAsync();

        Assert.AreEqual(40_000, value);
    }

    [TestMethod]
    public async Task GetHighWaterTokens_SettingFromPlane_OverridesConfiguration()
    {
        var api = new InMemoryDncModuleApi();
        await api.SetSettingAsync("HighWaterTokens", "38000");
        var provider = CreateProvider(api, new Dictionary<string, string?>
        {
            ["AI:Context:HighWaterTokens"] = "40000"
        });

        var value = await provider.GetHighWaterTokensAsync();

        Assert.AreEqual(38_000, value);
    }

    [TestMethod]
    public async Task GetIntSettingAsync_ParsesValidSetting()
    {
        var api = new InMemoryDncModuleApi();
        await api.SetSettingAsync("CustomNumber", "42");
        var provider = CreateProvider(api);

        var value = await provider.GetIntSettingAsync("CustomNumber", "AI:CustomNumber", 7);

        Assert.AreEqual(42, value);
    }

    private static AiSettingsProvider CreateProvider(
        InMemoryDncModuleApi api,
        Dictionary<string, string?>? configuration = null)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(configuration ?? new Dictionary<string, string?>())
            .Build();

        return new AiSettingsProvider(api, config, NullLogger<AiSettingsProvider>.Instance);
    }
}
