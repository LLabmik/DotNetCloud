using DotNetCloud.ModulePackaging;

namespace DotNetCloud.Core.Server.Tests.Packaging;

/// <summary>
/// Tests for the <c>Modules:Store</c> trusted-key pins and the freshness/trust bounds (S-4, S-10).
/// </summary>
[TestClass]
public class ModuleStoreOptionsTests
{
    [TestMethod]
    public void GetPinValidationProblems_WellFormedPin_ReturnsEmpty()
    {
        var key = Ed25519Signature.GenerateKeyPair("store-key");
        var options = new ModuleStoreOptions
        {
            TrustedKeys = new Dictionary<string, string>(StringComparer.Ordinal) { [key.KeyId] = key.PublicKey },
        };

        Assert.AreEqual(0, options.GetPinValidationProblems().Count);
    }

    [TestMethod]
    public void GetPinValidationProblems_NotBase64_ReportsActionableProblem()
    {
        var options = new ModuleStoreOptions
        {
            TrustedKeys = new Dictionary<string, string>(StringComparer.Ordinal) { ["store-key"] = "not base64!" },
        };

        var problems = options.GetPinValidationProblems();

        Assert.AreEqual(1, problems.Count);
        StringAssert.Contains(problems[0], "store-key");
        StringAssert.Contains(problems[0], "base64");
    }

    [TestMethod]
    public void GetPinValidationProblems_TruncatedKey_ReportsByteCount()
    {
        var options = new ModuleStoreOptions
        {
            TrustedKeys = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["store-key"] = Convert.ToBase64String(new byte[16]),
            },
        };

        var problems = options.GetPinValidationProblems();

        Assert.AreEqual(1, problems.Count);
        StringAssert.Contains(problems[0], "16 bytes");
    }

    [TestMethod]
    public void GetEffectiveTrustedKeys_MalformedPin_IsKeptSoVerificationFailsClosed()
    {
        var options = new ModuleStoreOptions
        {
            TrustedKeys = new Dictionary<string, string>(StringComparer.Ordinal) { ["store-key"] = "not base64!" },
        };

        // Validation only reports the problem; removing the pin would silently widen trust.
        CollectionAssert.Contains(
            options.GetEffectiveTrustedKeys().Keys.ToArray(), "store-key");
    }

    [TestMethod]
    public void Defaults_FreshnessBounds_AreBackwardsCompatible()
    {
        var options = new ModuleStoreOptions();

        Assert.IsNull(options.MinCatalogueGeneratedAt, "no absolute floor unless an operator sets one");
        Assert.AreEqual(TimeSpan.FromHours(24), options.MaxRegistryStaleAge);
    }
}
