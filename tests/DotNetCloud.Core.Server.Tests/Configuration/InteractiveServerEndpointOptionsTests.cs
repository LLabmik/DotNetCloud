using DotNetCloud.Core.Server;
using Microsoft.AspNetCore.Components.Server;

namespace DotNetCloud.Core.Server.Tests.Configuration;

/// <summary>
/// Tests for the Blazor Server endpoint options used by the interactive server render mode.
/// </summary>
[TestClass]
public class InteractiveServerEndpointOptionsTests
{
    [TestMethod]
    public void ConfigureInteractiveServerEndpointOptions_DisablesWebSocketCompression()
    {
        var options = new ServerComponentsEndpointOptions();

        Program.ConfigureInteractiveServerEndpointOptions(options);

        Assert.IsTrue(
            options.DisableWebSocketCompression,
            "WebSocket compression must be disabled — proxy-terminated clients (IIS ARR) drop " +
            "permessage-deflate circuits with WebSocket status 1006.");
    }

    [TestMethod]
    public void ConfigureInteractiveServerEndpointOptions_NullOptions_Throws()
    {
        Assert.ThrowsExactly<ArgumentNullException>(
            () => Program.ConfigureInteractiveServerEndpointOptions(null!));
    }
}
