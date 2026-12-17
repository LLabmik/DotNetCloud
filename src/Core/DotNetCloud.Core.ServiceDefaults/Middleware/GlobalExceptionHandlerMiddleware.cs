using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Text.Json;
using DotNetCloud.Core.Errors;

namespace DotNetCloud.Core.ServiceDefaults.Middleware;

/// <summary>
/// Middleware for global exception handling.
/// </summary>
public class GlobalExceptionHandlerMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<GlobalExceptionHandlerMiddleware> _logger;
    private readonly bool _includeStackTrace;

    /// <summary>
    /// Initializes a new instance of the <see cref="GlobalExceptionHandlerMiddleware"/> class.
    /// </summary>
    /// <param name="next">The next middleware in the pipeline.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="includeStackTrace">Whether to include stack traces in error responses.</param>
    public GlobalExceptionHandlerMiddleware(
        RequestDelegate next,
        ILogger<GlobalExceptionHandlerMiddleware> logger,
        bool includeStackTrace = false)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _includeStackTrace = includeStackTrace;
    }

    /// <summary>
    /// Invokes the middleware.
    /// </summary>
    /// <param name="context">The HTTP context.</param>
    /// <returns>A task representing the middleware execution.</returns>
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            await HandleExceptionAsync(context, ex);
        }
    }

    private async Task HandleExceptionAsync(HttpContext context, Exception exception)
    {
        _logger.LogError(
            exception,
            "Unhandled exception occurred while processing request {Method} {Path}",
            LogSanitizer.Sanitize(context.Request.Method),
            LogSanitizer.Sanitize(context.Request.Path.Value));

        var (statusCode, errorCode, message) = MapException(exception);

        // A streaming response may already have started; the error handler cannot replace it. Log
        // and leave the connection to end instead of throwing a second exception here.
        if (context.Response.HasStarted)
        {
            _logger.LogError(exception, "Exception after the response started; cannot write an error body.");
            return;
        }

        context.Response.Clear();
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json";

        var errorResponse = new ErrorResponse
        {
            Code = errorCode,
            Message = message,
            RequestId = context.TraceIdentifier,
            Timestamp = DateTimeOffset.UtcNow
        };

        if (_includeStackTrace)
        {
            errorResponse.Details = new
            {
                exceptionType = exception.GetType().Name,
                stackTrace = exception.StackTrace,
                innerException = exception.InnerException?.Message
            };
        }

        var json = JsonSerializer.Serialize(errorResponse, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        });

        await context.Response.WriteAsync(json);
    }

    private (int statusCode, string errorCode, string message) MapException(Exception exception)
    {
        return exception switch
        {
            UnauthorizedException => (
                (int)HttpStatusCode.Unauthorized,
                "UNAUTHORIZED",
                exception.Message),

            CapabilityNotGrantedException => (
                (int)HttpStatusCode.Forbidden,
                ErrorCodes.CapabilityNotGranted,
                exception.Message),

            ValidationException => (
                (int)HttpStatusCode.BadRequest,
                "VALIDATION_ERROR",
                exception.Message),

            ModuleNotFoundException => (
                (int)HttpStatusCode.NotFound,
                "MODULE_NOT_FOUND",
                exception.Message),

            // ArgumentException and InvalidOperationException are used internally with messages
            // that contain database and identity detail. Return a generic message and keep the real
            // one in the log; only the DotNetCloud error types above are designed to be shown.
            ArgumentNullException or ArgumentException => (
                (int)HttpStatusCode.BadRequest,
                "INVALID_ARGUMENT",
                "The request was invalid."),

            NameConflictException => (
                (int)HttpStatusCode.Conflict,
                "NAME_CONFLICT",
                exception.Message),

            System.InvalidOperationException => (
                (int)HttpStatusCode.Conflict,
                "INVALID_OPERATION",
                "The operation could not be completed."),

            NotImplementedException => (
                (int)HttpStatusCode.NotImplemented,
                "NOT_IMPLEMENTED",
                exception.Message),

            _ => (
                (int)HttpStatusCode.InternalServerError,
                "INTERNAL_ERROR",
                "An unexpected error occurred. Please try again later.")
        };
    }

    private class ErrorResponse
    {
        public string Code { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string? RequestId { get; set; }
        public DateTimeOffset Timestamp { get; set; }
        public object? Details { get; set; }
    }
}
