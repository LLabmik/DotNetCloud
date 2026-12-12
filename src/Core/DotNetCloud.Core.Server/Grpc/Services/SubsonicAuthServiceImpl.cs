using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.Grpc.SubsonicAuth;
using DotNetCloud.Core.Server.Services;
using Grpc.Core;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Server.Grpc.Services;

/// <summary>
/// gRPC implementation of the SubsonicAuth service.
/// </summary>
/// <remarks>
/// Only the Music module may call this. The module peer interceptor already proved the caller
/// holds a supervisor-issued module token; this service additionally pins the module id so another
/// module cannot use the endpoint to guess a user's Subsonic app password. Failures go through
/// ASP.NET Identity's lockout counter and return one generic message, so the response never says
/// whether the username exists.
/// </remarks>
internal sealed class SubsonicAuthServiceImpl
    : global::DotNetCloud.Core.Grpc.SubsonicAuth.SubsonicAuth.SubsonicAuthBase
{
    /// <summary>The only module allowed to verify Subsonic credentials.</summary>
    internal const string MusicModuleId = "dotnetcloud.music";

    private const string GenericFailure = "Invalid username or password.";

    private readonly UserManager<ApplicationUser> _users;
    private readonly ISubsonicCredentialService _credentials;
    private readonly ILogger<SubsonicAuthServiceImpl> _logger;

    /// <summary>Initializes a new instance of the <see cref="SubsonicAuthServiceImpl"/> class.</summary>
    /// <param name="users">Identity user manager.</param>
    /// <param name="credentials">Per-user Subsonic credential store.</param>
    /// <param name="logger">Logger.</param>
    public SubsonicAuthServiceImpl(
        UserManager<ApplicationUser> users,
        ISubsonicCredentialService credentials,
        ILogger<SubsonicAuthServiceImpl> logger)
    {
        _users = users;
        _credentials = credentials;
        _logger = logger;
    }

    /// <inheritdoc />
    public override async Task<VerifySubsonicCredentialResponse> Verify(
        VerifySubsonicCredentialRequest request,
        ServerCallContext context)
    {
        var authenticatedModuleId = GetAuthenticatedModuleId(context);
        if (!string.Equals(authenticatedModuleId, MusicModuleId, StringComparison.Ordinal)
            || !string.Equals(authenticatedModuleId, request.CallerModuleId, StringComparison.Ordinal))
        {
            _logger.LogWarning(
                "SubsonicAuth.Verify denied for module {ModuleId} (request claimed {ClaimedModuleId})",
                LogSanitizer.Sanitize(authenticatedModuleId ?? "unknown"),
                LogSanitizer.Sanitize(request.CallerModuleId));
            return Fail("Caller is not allowed to verify Subsonic credentials.");
        }

        if (string.IsNullOrWhiteSpace(request.Username)
            || (string.IsNullOrEmpty(request.Password)
                && (string.IsNullOrEmpty(request.Token) || string.IsNullOrEmpty(request.Salt))))
        {
            return Fail(GenericFailure);
        }

        var user = await _users.FindByNameAsync(request.Username);
        if (user is null || !user.IsActive)
        {
            _logger.LogInformation(
                "Subsonic credential rejected: unknown or inactive user {Username}",
                LogSanitizer.Sanitize(request.Username));
            return Fail(GenericFailure);
        }

        if (await _users.IsLockedOutAsync(user))
        {
            _logger.LogWarning("Subsonic credential rejected: user {UserId} is locked out", user.Id);
            return Fail("Account is locked. Try again later.");
        }

        var verified = await _credentials.VerifyAsync(
            user.Id,
            request.Password,
            request.Token,
            request.Salt,
            context.CancellationToken);

        if (!verified)
        {
            await _users.AccessFailedAsync(user);
            _logger.LogWarning("Subsonic credential rejected for user {UserId}", user.Id);
            return Fail(GenericFailure);
        }

        await _users.ResetAccessFailedCountAsync(user);

        return new VerifySubsonicCredentialResponse
        {
            Success = true,
            UserId = user.Id.ToString(),
            Username = user.UserName ?? request.Username,
        };
    }

    private static VerifySubsonicCredentialResponse Fail(string reason) =>
        new() { Success = false, ErrorDescription = reason };

    private static string? GetAuthenticatedModuleId(ServerCallContext context)
    {
        if (context.UserState.TryGetValue("ModuleId", out var value) && value is string moduleId)
        {
            return moduleId;
        }

        return null;
    }
}
