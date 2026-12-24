using DotNetCloud.Core.Server.AdminCli;

namespace DotNetCloud.Core.Server.Tests.AdminCli;

[TestClass]
public sealed class AdminCliConfirmationServiceTests
{
    [TestMethod]
    public void TryConsume_ValidToken_IsSingleUse()
    {
        var service = new AdminCliConfirmationService();
        var userId = Guid.NewGuid();
        var token = service.Issue(userId, "module uninstall dotnetcloud.example");

        Assert.IsTrue(service.TryConsume(userId, "module uninstall dotnetcloud.example", token));
        Assert.IsFalse(service.TryConsume(userId, "module uninstall dotnetcloud.example", token));
    }

    [TestMethod]
    public void TryConsume_WrongUser_IsRejected()
    {
        var service = new AdminCliConfirmationService();
        var token = service.Issue(Guid.NewGuid(), "data-store destroy dotnetcloud.files");

        Assert.IsFalse(service.TryConsume(Guid.NewGuid(), "data-store destroy dotnetcloud.files", token));
    }

    [TestMethod]
    public void TryConsume_WrongCommand_IsRejected()
    {
        var service = new AdminCliConfirmationService();
        var userId = Guid.NewGuid();
        var token = service.Issue(userId, "module uninstall dotnetcloud.example");

        Assert.IsFalse(service.TryConsume(userId, "module uninstall dotnetcloud.files", token));
    }

    [TestMethod]
    public void TryConsume_MissingToken_IsRejected()
    {
        var service = new AdminCliConfirmationService();

        Assert.IsFalse(service.TryConsume(Guid.NewGuid(), "module uninstall x", null));
        Assert.IsFalse(service.TryConsume(Guid.NewGuid(), "module uninstall x", "   "));
    }
}
