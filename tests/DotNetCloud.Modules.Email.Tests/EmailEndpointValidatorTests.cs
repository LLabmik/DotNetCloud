// Licensed under the Apache License, Version 2.0.

using DotNetCloud.Core.Errors;
using DotNetCloud.Modules.Email.Data.Services;

namespace DotNetCloud.Modules.Email.Tests;

/// <summary>
/// Unit tests for <see cref="EmailEndpointValidator"/>.
/// </summary>
[TestClass]
public class EmailEndpointValidatorTests
{
    private static ImapSmtpCredentials Credentials(string imapHost, int imapPort = 993, string smtpHost = "smtp.example.com")
    {
        return new ImapSmtpCredentials
        {
            ImapHost = imapHost,
            ImapPort = imapPort,
            SmtpHost = smtpHost,
            SmtpPort = 587,
            Username = "user",
            Password = "secret"
        };
    }

    [TestMethod]
    public async Task ValidateAsync_WhenImapHostIsLoopback_Throws()
    {
        await Assert.ThrowsExactlyAsync<ValidationException>(
            () => EmailEndpointValidator.ValidateAsync(Credentials("127.0.0.1")));
    }

    [TestMethod]
    public async Task ValidateAsync_WhenImapHostIsCloudMetadata_Throws()
    {
        await Assert.ThrowsExactlyAsync<ValidationException>(
            () => EmailEndpointValidator.ValidateAsync(Credentials("169.254.169.254")));
    }

    [TestMethod]
    public async Task ValidateAsync_WhenImapHostIsPrivate_Throws()
    {
        await Assert.ThrowsExactlyAsync<ValidationException>(
            () => EmailEndpointValidator.ValidateAsync(Credentials("192.168.1.10")));
    }

    [TestMethod]
    public async Task ValidateAsync_WhenPortIsOutOfRange_Throws()
    {
        await Assert.ThrowsExactlyAsync<ValidationException>(
            () => EmailEndpointValidator.ValidateAsync(Credentials("mail.example.com", imapPort: 0)));
    }
}
