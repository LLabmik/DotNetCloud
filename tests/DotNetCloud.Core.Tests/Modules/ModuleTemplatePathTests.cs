using DotNetCloud.Core.Modules.Ui;

namespace DotNetCloud.Core.Tests.Modules;

/// <summary>
/// Hostile-input tests for <see cref="ModuleTemplatePath"/>: manifest-declared route templates are
/// expanded into core-owned URLs, so schemes, traversal, query/fragment injection and duplicate
/// placeholders must be refused.
/// </summary>
[TestClass]
public class ModuleTemplatePathTests
{
    [TestMethod]
    [DataRow("boards/{externalId}", "/boards/abc-1")]
    [DataRow("/boards/{id}", "/boards/abc-1")]
    [DataRow("embed/{externalId}/view", "/embed/abc-1/view")]
    public void Expand_ValidTemplate_ProducesModuleRelativePath(string template, string expected)
    {
        Assert.AreEqual(expected, ModuleTemplatePath.Expand(template, "abc-1"));
    }

    [TestMethod]
    [DataRow("../secret")]
    [DataRow("boards/../secret")]
    [DataRow("boards/{externalId}/..")]
    [DataRow("./boards/{externalId}")]
    [DataRow("//evil.example/{externalId}")]
    [DataRow("https://evil.example/{externalId}")]
    [DataRow("boards\\{externalId}")]
    [DataRow("boards/{externalId}?next=evil")]
    [DataRow("boards/{externalId}#frag")]
    [DataRow("boards/{externalId}/{externalId}")]
    [DataRow("boards/{somethingElse}")]
    [DataRow("boards/{externalId")]
    [DataRow("boards/{externalId}\u0000")]
    [DataRow("boards/ {externalId}")]
    public void IsValidTemplate_HostileTemplate_IsRejected(string template)
    {
        Assert.IsFalse(ModuleTemplatePath.IsValidTemplate(template, requireToken: true, out var error));
        Assert.IsNotNull(error);
    }

    [TestMethod]
    public void IsValidTemplate_OverLengthTemplate_IsRejected()
    {
        var template = "boards/" + new string('a', ModuleTemplatePath.MaxTemplateLength) + "/{externalId}";

        Assert.IsFalse(ModuleTemplatePath.IsValidTemplate(template, requireToken: true, out _));
    }

    [TestMethod]
    public void IsValidTemplate_WithoutPlaceholder_WhenRequired_IsRejected()
    {
        Assert.IsFalse(ModuleTemplatePath.IsValidTemplate("boards/list", requireToken: true, out _));
        Assert.IsTrue(ModuleTemplatePath.IsValidTemplate("boards/list", requireToken: false, out _));
    }

    [TestMethod]
    public void Expand_ResourceIdWithPathAndPlaceholderCharacters_IsUrlEscaped()
    {
        var escaped = ModuleTemplatePath.Expand("boards/{externalId}", "a/b?c#d {id}");

        Assert.AreEqual("/boards/a%2Fb%3Fc%23d%20%7Bid%7D", escaped);
        Assert.IsFalse(escaped.Contains("/a/b", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow(".")]
    [DataRow("..")]
    public void Expand_DotOnlyResourceId_ThrowsArgumentException(string resourceId)
    {
        Assert.ThrowsExactly<ArgumentException>(() => ModuleTemplatePath.Expand("boards/{externalId}", resourceId));
    }

    [TestMethod]
    public void Expand_InvalidTemplate_ThrowsArgumentException()
    {
        Assert.ThrowsExactly<ArgumentException>(() => ModuleTemplatePath.Expand("../boards/{externalId}", "x"));
        Assert.ThrowsExactly<ArgumentException>(() => ModuleTemplatePath.Expand("boards/list", "x"));
    }
}
