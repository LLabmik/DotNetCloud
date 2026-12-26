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

    [TestMethod]
    public async Task GetDefaultModel_NoSetting_ReturnsGemma4()
    {
        var provider = CreateProvider(new InMemoryDncModuleApi());

        var value = await provider.GetDefaultModelAsync();

        Assert.AreEqual("gemma4:12b", value);
    }

    [TestMethod]
    public async Task GetContextWindowTokens_EmptyConfigurationValue_ReturnsDefault()
    {
        var provider = CreateProvider(new InMemoryDncModuleApi(), new Dictionary<string, string?>
        {
            ["AI:Context:ContextWindowTokens"] = string.Empty
        });

        var value = await provider.GetContextWindowTokensAsync();

        Assert.AreEqual(AiContextDefaults.ContextWindowTokens, value);
    }

    [TestMethod]
    public async Task GetHighWaterTokens_AboveWindowCeiling_IsClamped()
    {
        var api = new InMemoryDncModuleApi();
        await api.SetSettingAsync("ContextWindowTokens", "8192");
        await api.SetSettingAsync("OutputReserveTokens", "1000");
        await api.SetSettingAsync("SafetyMarginTokens", "500");
        await api.SetSettingAsync("HighWaterTokens", "20000");
        var provider = CreateProvider(api);

        var value = await provider.GetHighWaterTokensAsync();

        Assert.AreEqual(8192 - 1000 - 500, value);
    }

    [TestMethod]
    public async Task GetLowWaterTokens_NotBelowHighWater()
    {
        var api = new InMemoryDncModuleApi();
        await api.SetSettingAsync("ContextWindowTokens", "8192");
        await api.SetSettingAsync("OutputReserveTokens", "1000");
        await api.SetSettingAsync("SafetyMarginTokens", "500");
        await api.SetSettingAsync("HighWaterTokens", "2000");
        await api.SetSettingAsync("LowWaterTokens", "5000");
        var provider = CreateProvider(api);

        var value = await provider.GetLowWaterTokensAsync();

        Assert.AreEqual(1999, value);
    }

    [TestMethod]
    public async Task GetApiBaseUrl_RelativeUrl_FallsBackToDefault()
    {
        var provider = CreateProvider(new InMemoryDncModuleApi(), new Dictionary<string, string?>
        {
            ["AI:Ollama:BaseUrl"] = "not-a-url"
        });

        var value = await provider.GetApiBaseUrlAsync();

        Assert.AreEqual("http://localhost:11434/", value);
    }

    [TestMethod]
    public async Task GetRequestTimeoutSeconds_AboveMaximum_IsClamped()
    {
        var api = new InMemoryDncModuleApi();
        await api.SetSettingAsync("RequestTimeoutSeconds", "900");
        var provider = CreateProvider(api);

        var value = await provider.GetRequestTimeoutSecondsAsync();

        Assert.AreEqual(240, value);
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
