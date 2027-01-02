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
    /// <summary>Total time budget for one SMTP connection (connect, authenticate, send).</summary>
    public static readonly TimeSpan SocketTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan QuitTimeout = TimeSpan.FromSeconds(2);

    private const string TimeoutMessage = "The SMTP server did not respond within 10 seconds.";

    /// <inheritdoc />
    public Task SendAsync(
        AdminEmailRuntimeSettings settings,
        string toEmail,
        string toName,
        string subject,
        string htmlBody,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(toEmail);

        return SendMessageAsync(
            settings.Host,
            settings.Port,
            MapSecurity(settings.Security),
            settings.Username,
            settings.Password,
            settings.FromName,
            settings.FromAddress,
            toEmail,
            toName,
            subject,
            htmlBody,
            cancellationToken);
    }

    /// <summary>
    /// Sends one HTML message over SMTP under a single hard time budget. Shared by administrator
    /// mail and transactional mail so both behave the same way.
    /// </summary>
    internal static async Task SendMessageAsync(
        string host,
        int port,
        SecureSocketOptions security,
        string? username,
        string? password,
        string fromName,
        string fromAddress,
        string toEmail,
        string toName,
        string subject,
        string htmlBody,
        CancellationToken cancellationToken = default)
    {
        var message = new MimeMessage();
        var from = new MailboxAddress(fromName ?? string.Empty, fromAddress);
        message.From.Add(from);
        message.ReplyTo.Add(from);
        message.To.Add(new MailboxAddress(toName ?? string.Empty, toEmail));
        message.Subject = subject;
        message.Body = new BodyBuilder { HtmlBody = htmlBody }.ToMessageBody();

        using var client = new SmtpClient
        {
            Timeout = (int)SocketTimeout.TotalMilliseconds,
        };

        // MailKit's Timeout bounds each individual operation, so a slow server can still total
        // several multiples of it (connect + authenticate + send). Enforce one hard budget.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(SocketTimeout);

        try
        {
            await client.ConnectAsync(host, port, security, deadline.Token);
            if (!string.IsNullOrEmpty(username))
            {
                await client.AuthenticateAsync(username, password ?? string.Empty, deadline.Token);
            }

            await client.SendAsync(message, deadline.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(TimeoutMessage);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException(TimeoutMessage);
        }

        // SendAsync has returned, so the server already accepted the message. A slow or failed
        // QUIT must not turn that into a failure: the caller retries failures, and a retry would
        // send a duplicate copy.
        await DisconnectQuietlyAsync(client);
    }

    private static async Task DisconnectQuietlyAsync(SmtpClient client)
    {
        try
        {
            using var quit = new CancellationTokenSource(QuitTimeout);
            await client.DisconnectAsync(true, quit.Token);
        }
        catch (Exception)
        {
            try
            {
                await client.DisconnectAsync(false, CancellationToken.None);
            }
            catch (Exception)
            {
                // Best effort only; disposing the client closes the socket.
            }
        }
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
