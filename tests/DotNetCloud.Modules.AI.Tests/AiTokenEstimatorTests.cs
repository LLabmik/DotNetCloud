using DotNetCloud.Modules.AI.Services;

namespace DotNetCloud.Modules.AI.Tests;

/// <summary>
/// Tests for <see cref="AiTokenEstimator"/>.
/// </summary>
[TestClass]
public class AiTokenEstimatorTests
{
    [TestMethod]
    public void EstimateTokens_NullOrEmpty_ReturnsZero()
    {
        Assert.AreEqual(0, AiTokenEstimator.EstimateTokens(null));
        Assert.AreEqual(0, AiTokenEstimator.EstimateTokens(string.Empty));
    }

    [TestMethod]
    public void EstimateTokens_Prose_UsesProseFactor()
    {
        var text = new string('a', 380);

        Assert.AreEqual(100, AiTokenEstimator.EstimateTokens(text));
        Assert.AreEqual(AiTokenEstimator.ProseCharsPerToken, AiTokenEstimator.CharsPerTokenFor(text));
    }

    [TestMethod]
    public void EstimateTokens_Json_UsesStructuredFactor()
    {
        var text = "{\"key\":\"" + new string('a', 240) + "\"}";

        Assert.AreEqual(250, text.Length);
        Assert.AreEqual(100, AiTokenEstimator.EstimateTokens(text));
        Assert.AreEqual(AiTokenEstimator.StructuredCharsPerToken, AiTokenEstimator.CharsPerTokenFor(text));
    }

    [TestMethod]
    public void EstimateTokens_NonEmptyText_ReturnsAtLeastOneToken()
    {
        Assert.AreEqual(1, AiTokenEstimator.EstimateTokens("hi"));
    }
}
