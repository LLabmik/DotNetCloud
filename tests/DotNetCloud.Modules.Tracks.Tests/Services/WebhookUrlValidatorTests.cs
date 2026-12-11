using DotNetCloud.Modules.Tracks.Data.Services;

namespace DotNetCloud.Modules.Tracks.Tests.Services;

/// <summary>
/// Tests for the webhook SSRF guard.
/// </summary>
[TestClass]
public class WebhookUrlValidatorTests
{
    [TestMethod]
    public async Task ValidateAsync_LoopbackIp_IsRejected()
    {
        Assert.IsNotNull(await WebhookUrlValidator.ValidateAsync("http://127.0.0.1:9200/hook"));
    }

    [TestMethod]
    public async Task ValidateAsync_CloudMetadataAddress_IsRejected()
    {
        Assert.IsNotNull(await WebhookUrlValidator.ValidateAsync("http://169.254.169.254/latest/meta-data/"));
    }

    [TestMethod]
    public async Task ValidateAsync_PrivateRange_IsRejected()
    {
        Assert.IsNotNull(await WebhookUrlValidator.ValidateAsync("https://192.168.1.10/hook"));
        Assert.IsNotNull(await WebhookUrlValidator.ValidateAsync("https://10.0.0.5/hook"));
        Assert.IsNotNull(await WebhookUrlValidator.ValidateAsync("https://[::1]/hook"));
    }

    [TestMethod]
    public async Task ValidateAsync_UnsupportedScheme_IsRejected()
    {
        Assert.IsNotNull(await WebhookUrlValidator.ValidateAsync("file:///etc/passwd"));
        Assert.IsNotNull(await WebhookUrlValidator.ValidateAsync("gopher://example.com/"));
    }

    [TestMethod]
    public async Task ValidateAsync_RelativeUrl_IsRejected()
    {
        Assert.IsNotNull(await WebhookUrlValidator.ValidateAsync("/hooks/1"));
        Assert.IsNotNull(await WebhookUrlValidator.ValidateAsync(null));
    }
}
