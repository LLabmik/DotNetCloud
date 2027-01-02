using DotNetCloud.Core.Auth.Configuration;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace DotNetCloud.Core.Auth.Services;

/// <summary>
/// Sends one rendered administrator notification email to one recipient.
/// </summary>
/// <remarks>
/// Abstracted so tests can fake the SMTP transport.
/// </remarks>
public interface IAdminEmailTransport
{
    /// <summary>Sends a single HTML email using the given runtime SMTP settings.</summary>
    /// <param name="settings">Runtime SMTP + From settings.</param>
    /// <param name="toEmail">Recipient address.</param>
    /// <param name="toName">Recipient display name (may be empty).</param>
    /// <param name="subject">Subject line.</param>
    /// <param name="htmlBody">HTML body.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task SendAsync(
        AdminEmailRuntimeSettings settings,
        string toEmail,
        string toName,
        string subject,
        string htmlBody,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// MailKit-backed <see cref="IAdminEmailTransport"/>.
/// </summary>
public sealed class SmtpAdminEmailTransport : IAdminEmailTransport
{
    /// <summary>Socket timeout applied to connect/send operations.</summary>
    public static readonly TimeSpan SocketTimeout = TimeSpan.FromSeconds(10);

    /// <inheritdoc />
    public async Task SendAsync(
        AdminEmailRuntimeSettings settings,
        string toEmail,
        string toName,
        string subject,
        string htmlBody,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(toEmail);

        var message = new MimeMessage();
        var from = new MailboxAddress(settings.FromName, settings.FromAddress);
        message.From.Add(from);
        message.ReplyTo.Add(from);
        message.To.Add(new MailboxAddress(toName ?? string.Empty, toEmail));
        message.Subject = subject;
        message.Body = new BodyBuilder { HtmlBody = htmlBody }.ToMessageBody();

        using var client = new SmtpClient
        {
            Timeout = (int)SocketTimeout.TotalMilliseconds,
        };

        await client.ConnectAsync(settings.Host, settings.Port, MapSecurity(settings.Security), cancellationToken);
        if (!string.IsNullOrEmpty(settings.Username))
        {
            await client.AuthenticateAsync(settings.Username, settings.Password, cancellationToken);
        }

        await client.SendAsync(message, cancellationToken);
        await client.DisconnectAsync(true, cancellationToken);
    }

    /// <summary>Maps the stored security mode to MailKit's <see cref="SecureSocketOptions"/>.</summary>
    /// <param name="security">The stored security mode value.</param>
    public static SecureSocketOptions MapSecurity(string? security) => security switch
    {
        "StartTls" => SecureSocketOptions.StartTls,
        "SslOnConnect" => SecureSocketOptions.SslOnConnect,
        "None" => SecureSocketOptions.None,
        _ => SecureSocketOptions.Auto,
    };
}
