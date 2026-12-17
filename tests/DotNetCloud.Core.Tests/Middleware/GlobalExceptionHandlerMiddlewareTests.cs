namespace DotNetCloud.Core.Tests.Middleware;

using System.Text.Json;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Errors;
using DotNetCloud.Core.ServiceDefaults.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

/// <summary>
/// Tests for <see cref="GlobalExceptionHandlerMiddleware"/>: the REST mapping must emit the
/// catalogue code from <see cref="ErrorCodes"/> rather than a long-form alias, so a client
/// cannot observe two spellings for the same refusal.
/// </summary>
[TestClass]
public class GlobalExceptionHandlerMiddlewareTests
{
    [TestMethod]
    public async Task InvokeAsync_CapabilityNotGrantedException_Returns403WithCatalogueCode()
    {
        // Arrange
        var context = CreateContext();
        var middleware = CreateThrowingMiddleware(
            new CapabilityNotGrantedException(
                "IFileDirectory",
                new CallerContext(Guid.CreateVersion7(), [], CallerType.User)));

        // Act
        await middleware.InvokeAsync(context);

        // Assert
        Assert.AreEqual(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.AreEqual(ErrorCodes.CapabilityNotGranted, await ReadErrorCodeAsync(context));
    }

    [TestMethod]
    public async Task InvokeAsync_UnauthorizedException_Returns401WithCatalogueCode()
    {
        // Arrange
        var context = CreateContext();
        var middleware = CreateThrowingMiddleware(new UnauthorizedException("not signed in"));

        // Act
        await middleware.InvokeAsync(context);

        // Assert
        Assert.AreEqual(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.AreEqual("UNAUTHORIZED", await ReadErrorCodeAsync(context));
    }

    [TestMethod]
    public async Task InvokeAsync_InvalidOperationException_ReturnsGenericMessage()
    {
        // Internal service messages can contain identity or database detail; they must be logged,
        // not returned to an unauthenticated caller.
        var context = CreateContext();
        // Explicitly the BCL type: DotNetCloud.Core.Errors also has an InvalidOperationException
        // that is a designed API error and keeps its message.
        var middleware = CreateThrowingMiddleware(
            new System.InvalidOperationException("Registration failed: DuplicateUserName: 'admin' is taken"));

        await middleware.InvokeAsync(context);

        Assert.AreEqual(StatusCodes.Status409Conflict, context.Response.StatusCode);
        Assert.AreEqual("INVALID_OPERATION", await ReadErrorCodeAsync(context));
        var message = await ReadMessageAsync(context);
        Assert.IsNotNull(message);
        Assert.AreEqual("The operation could not be completed.", message);
        Assert.IsFalse(message!.Contains("admin", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task InvokeAsync_CrlfInRequestPathAndMethod_SanitizesLogEntry()
    {
        // Request-supplied values reach the error log; CR/LF must be neutralised so a hostile
        // request cannot forge extra log entries (cs/log-forging).
        var context = CreateContext();
        context.Request.Method = "GET\r\nINFO forged";
        context.Request.Path = "/api/v1/test\r\nWARN injected";
        var logger = new CapturingLogger<GlobalExceptionHandlerMiddleware>();
        var middleware = new GlobalExceptionHandlerMiddleware(
            _ => throw new System.InvalidOperationException("boom"),
            logger);

        await middleware.InvokeAsync(context);

        Assert.IsTrue(logger.Messages.Count > 0, "the unhandled exception must be logged");
        Assert.IsTrue(
            logger.Messages.Any(m => m.Contains("GET INFO forged", StringComparison.Ordinal)),
            "the sanitized request values should still be present");
        Assert.IsFalse(
            logger.Messages.Any(m => m.Contains('\r') || m.Contains('\n')),
            "CR/LF from the request must not reach a log message");
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, null));
    }

    private static DefaultHttpContext CreateContext()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "GET";
        context.Request.Path = "/api/v1/test";
        context.Response.Body = new MemoryStream();
        return context;
    }

    private static GlobalExceptionHandlerMiddleware CreateThrowingMiddleware(Exception exception) =>
        new(
            _ => throw exception,
            NullLogger<GlobalExceptionHandlerMiddleware>.Instance);

    private static async Task<string?> ReadErrorCodeAsync(HttpContext context)
    {
        context.Response.Body.Position = 0;
        using var json = await JsonDocument.ParseAsync(context.Response.Body);
        return json.RootElement.GetProperty("code").GetString();
    }

    private static async Task<string?> ReadMessageAsync(HttpContext context)
    {
        context.Response.Body.Position = 0;
        using var json = await JsonDocument.ParseAsync(context.Response.Body);
        return json.RootElement.GetProperty("message").GetString();
    }
}
