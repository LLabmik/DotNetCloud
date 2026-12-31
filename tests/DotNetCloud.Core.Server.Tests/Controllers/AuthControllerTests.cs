using System.Text.Json;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Server.Controllers;
using DotNetCloud.Core.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Controllers;

/// <summary>
/// Tests for <see cref="AuthController"/> error mapping.
/// </summary>
[TestClass]
public sealed class AuthControllerTests
{
    [TestMethod]
    public async Task RegisterAsync_DemoLimitReached_Returns429WithFriendlyMessage()
    {
        // Arrange — the auth service refuses the registration because every demo slot is taken.
        const string refusal = "Thanks for your interest! All 1 demo spots are currently in use. " +
                               "Demo accounts are automatically deleted 5 days after they are created.";

        var authService = new Mock<IAuthService>();
        authService
            .Setup(s => s.RegisterAsync(It.IsAny<RegisterRequest>(), It.IsAny<CallerContext>()))
            .ThrowsAsync(new DemoAccountLimitReachedException(refusal));

        var auditLogger = new Mock<IAuditLogger>();
        var controller = CreateController(authService.Object, auditLogger.Object);

        var request = new RegisterRequest
        {
            Username = "blocked-demo",
            Email = "blocked-demo@example.com",
            Password = "P@ssw0rd!",
            DisplayName = "Blocked Demo",
        };

        // Act
        var result = await controller.RegisterAsync(request);

        // Assert — 429 with the DEMO_LIMIT_REACHED code and the friendly message intact.
        var objectResult = result as ObjectResult;
        Assert.IsNotNull(objectResult, "Expected an ObjectResult carrying the 429 payload.");
        Assert.AreEqual(StatusCodes.Status429TooManyRequests, objectResult.StatusCode);

        var json = JsonSerializer.Serialize(objectResult.Value);
        StringAssert.Contains(json, "DEMO_LIMIT_REACHED");
        StringAssert.Contains(json, refusal);

        auditLogger.Verify(
            l => l.LogAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "A refused registration must not be audited as a created user.");
    }

    [TestMethod]
    public void DemoAccountLimitReachedException_IsNotAnInvalidOperationException()
    {
        // The capacity refusal must not be catchable by a generic InvalidOperationException
        // ("registration failed") handler, which would replace the friendly message with a
        // generic error.
        Assert.IsFalse(
            typeof(DemoAccountLimitReachedException).IsSubclassOf(typeof(InvalidOperationException)),
            "DemoAccountLimitReachedException must not derive from InvalidOperationException.");
    }

    private static AuthController CreateController(IAuthService authService, IAuditLogger auditLogger)
        => new(authService, auditLogger, new Mock<ILogger<AuthController>>().Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext(),
            },
        };
}
