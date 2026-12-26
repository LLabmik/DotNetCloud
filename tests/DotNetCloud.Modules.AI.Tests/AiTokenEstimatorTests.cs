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

    [TestMethod]
    public void TruncateToTokenBudget_EmojiAtBoundary_TerminatesWithoutSplittingSurrogate()
    {
        var truncated = AiTokenEstimator.TruncateToTokenBudget("ab😀", 1);

        Assert.IsTrue(truncated.Length > 0);
        Assert.IsFalse(truncated.Any(char.IsSurrogate) && HasUnpairedSurrogate(truncated));
    }

    [TestMethod]
    public void TruncateToTokenBudget_LongEmojiText_StaysWithinBudget()
    {
        var content = new string('a', 40) + "😀" + new string('b', 4000);

        var truncated = AiTokenEstimator.TruncateToTokenBudget(content, 40);

        Assert.IsTrue(AiTokenEstimator.EstimateTokens(truncated) <= 40);
        Assert.IsFalse(HasUnpairedSurrogate(truncated));
    }

    [TestMethod]
    public void TruncateToTokenBudget_ZeroBudget_ReturnsEmpty()
    {
        Assert.AreEqual(string.Empty, AiTokenEstimator.TruncateToTokenBudget("some text", 0));
    }

    private static bool HasUnpairedSurrogate(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]))
                {
                    return true;
                }

                i++;
            }
            else if (char.IsLowSurrogate(value[i]))
            {
                return true;
            }
        }

        return false;
    }
}
