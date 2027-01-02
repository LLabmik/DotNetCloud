using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.DTOs;

namespace DotNetCloud.Core.Auth.Tests.Services;

/// <summary>
/// Tests for <see cref="AdminEmailTemplateRenderer"/>.
/// </summary>
[TestClass]
public class AdminEmailTemplateRendererTests
{
    private readonly AdminEmailTemplateRenderer _renderer = new();

    [TestMethod]
    public void RenderSubject_IncludesOrganizationAndTitle()
    {
        var model = new AdminEmailTemplateModel
        {
            Title = "New user registered",
            Summary = "Summary",
            OrganizationName = "Example Org",
        };

        Assert.AreEqual("[Example Org] New user registered", _renderer.RenderSubject(model));
    }

    [TestMethod]
    public void RenderHtml_EncodesEveryDynamicValue()
    {
        var model = new AdminEmailTemplateModel
        {
            Title = "<script>alert('t')</script>",
            Summary = "<b>sum</b> & more",
            OrganizationName = "<Org>",
            DetailRows = [new AdminEmailDetailRow("<label>", "<script>alert('v')</script>")],
            ActionUrl = "/admin/users?x=<y>",
            BaseUrl = "https://cloud.example.com",
            OccurredAtUtc = new DateTime(2027, 1, 1, 12, 30, 0, DateTimeKind.Utc),
        };

        var html = _renderer.RenderHtml(model);

        Assert.IsFalse(html.Contains("<script>", StringComparison.OrdinalIgnoreCase));
        StringAssert.Contains(html, "&lt;script&gt;");
        StringAssert.Contains(html, "&lt;Org&gt;");
        StringAssert.Contains(html, "&lt;b&gt;sum&lt;/b&gt; &amp; more");
        StringAssert.Contains(html, "&lt;label&gt;");
        StringAssert.Contains(html, "2027-01-01 12:30:00");
    }

    [TestMethod]
    public void RenderHtml_WithBaseUrlAndRelativeAction_BuildsAbsoluteLink()
    {
        var model = new AdminEmailTemplateModel
        {
            Title = "Title",
            Summary = "Summary",
            ActionUrl = "/admin/users",
            BaseUrl = "https://cloud.example.com/",
        };

        var html = _renderer.RenderHtml(model);

        StringAssert.Contains(html, "href=\"https://cloud.example.com/admin/users\"");
        StringAssert.Contains(html, "Open in DotNetCloud");
    }

    [TestMethod]
    public void RenderHtml_WithoutBaseUrl_OmitsActionLink()
    {
        var model = new AdminEmailTemplateModel
        {
            Title = "Title",
            Summary = "Summary",
            ActionUrl = "/admin/users",
            BaseUrl = "",
        };

        var html = _renderer.RenderHtml(model);

        Assert.IsFalse(html.Contains("Open in DotNetCloud", StringComparison.Ordinal));
    }

    [TestMethod]
    public void RenderHtml_IncludesFooterAndNoImages()
    {
        var model = new AdminEmailTemplateModel
        {
            Title = "Title",
            Summary = "Summary",
        };

        var html = _renderer.RenderHtml(model);

        StringAssert.Contains(html, "Sent by DotNetCloud to administrator accounts.");
        Assert.IsFalse(html.Contains("<img", StringComparison.OrdinalIgnoreCase));
    }
}
