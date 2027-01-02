using DotNetCloud.Core.Constants;
using DotNetCloud.Core.DTOs;
using MimeKit;

namespace DotNetCloud.Core.Auth.Services;

/// <summary>
/// Validates and normalizes administrator email notification settings. Shared by the admin API
/// and the settings provider so the server never trusts client-side validation alone.
/// </summary>
public static class AdminEmailSettingsValidator
{
    /// <summary>Validates an update payload.</summary>
    /// <param name="dto">The payload to validate.</param>
    /// <returns>A human-readable error message, or <see langword="null"/> when valid.</returns>
    public static string? Validate(AdminEmailSettingsUpdateDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);

        var host = (dto.Host ?? string.Empty).Trim();
        var username = (dto.Username ?? string.Empty).Trim();
        var fromAddress = (dto.FromAddress ?? string.Empty).Trim();
        var fromName = (dto.FromName ?? string.Empty).Trim();
        var baseUrl = (dto.BaseUrl ?? string.Empty).Trim();

        if (ContainsControlChars(host) || host.Any(char.IsWhiteSpace))
        {
            return "The SMTP host must not contain whitespace or control characters.";
        }

        if (host.Contains("://", StringComparison.Ordinal))
        {
            return "The SMTP host must be a hostname, not a URL.";
        }

        if (dto.Enabled && host.Length == 0)
        {
            return "An SMTP host is required when email notifications are enabled.";
        }

        if (dto.Port < SystemSettingKeys.AdminEmailPortMin || dto.Port > SystemSettingKeys.AdminEmailPortMax)
        {
            return $"The SMTP port must be between {SystemSettingKeys.AdminEmailPortMin} and {SystemSettingKeys.AdminEmailPortMax}.";
        }

        if (dto.DailyRelayLimit < SystemSettingKeys.AdminEmailDailyRelayLimitMin
            || dto.DailyRelayLimit > SystemSettingKeys.AdminEmailDailyRelayLimitMax)
        {
            return $"The daily relay limit must be between {SystemSettingKeys.AdminEmailDailyRelayLimitMin} and {SystemSettingKeys.AdminEmailDailyRelayLimitMax} (0 = no limit).";
        }

        var security = NormalizeSecurity(dto.Security);
        if (security is null)
        {
            return "The SMTP security mode must be StartTls, SslOnConnect or None.";
        }

        if (string.Equals(security, SystemSettingKeys.AdminEmailSecurityNone, StringComparison.Ordinal)
            && username.Length > 0)
        {
            return "Security 'None' cannot be combined with an SMTP username (the password would be sent in plaintext).";
        }

        if (ContainsControlChars(username))
        {
            return "The SMTP username must not contain control characters.";
        }

        if (ContainsControlChars(fromName))
        {
            return "The From name must not contain control characters.";
        }

        if (dto.Enabled && fromAddress.Length == 0)
        {
            return "A From address is required when email notifications are enabled.";
        }

        if (fromAddress.Length > 0 && !IsValidEmail(fromAddress))
        {
            return "The From address is not a valid email address.";
        }

        if (baseUrl.Length > 0 && !IsAbsoluteHttpUrl(baseUrl))
        {
            return "The base URL must be an absolute http(s) URL.";
        }

        foreach (var recipient in SplitExtraRecipients(dto.ExtraRecipients))
        {
            if (!IsValidEmail(recipient))
            {
                return "One or more extra recipients is not a valid email address.";
            }
        }

        return null;
    }

    /// <summary>Normalizes a security mode value to its canonical constant name.</summary>
    /// <param name="value">The submitted value.</param>
    /// <returns>The canonical value, or <see langword="null"/> when not one of the accepted modes.</returns>
    public static string? NormalizeSecurity(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return SystemSettingKeys.AdminEmailSecurityDefault;
        }

        if (string.Equals(trimmed, SystemSettingKeys.AdminEmailSecurityStartTls, StringComparison.OrdinalIgnoreCase))
        {
            return SystemSettingKeys.AdminEmailSecurityStartTls;
        }

        if (string.Equals(trimmed, SystemSettingKeys.AdminEmailSecuritySslOnConnect, StringComparison.OrdinalIgnoreCase))
        {
            return SystemSettingKeys.AdminEmailSecuritySslOnConnect;
        }

        if (string.Equals(trimmed, SystemSettingKeys.AdminEmailSecurityNone, StringComparison.OrdinalIgnoreCase))
        {
            return SystemSettingKeys.AdminEmailSecurityNone;
        }

        return null;
    }

    /// <summary>Splits a comma-separated recipient list into trimmed non-empty entries.</summary>
    /// <param name="value">The comma-separated string.</param>
    public static IReadOnlyList<string> SplitExtraRecipients(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [];
        }

        return value
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(entry => entry.Length > 0)
            .ToList();
    }

    /// <summary>Normalizes a comma-separated recipient list to its canonical stored form.</summary>
    /// <param name="value">The comma-separated string.</param>
    public static string NormalizeExtraRecipients(string? value) =>
        string.Join(", ", SplitExtraRecipients(value));

    /// <summary>Checks whether the value is a bare email address (no display name, no control characters).</summary>
    /// <param name="value">The candidate address.</param>
    public static bool IsValidEmail(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || ContainsControlChars(value) || value.Any(char.IsWhiteSpace))
        {
            return false;
        }

        var at = value.IndexOf('@');
        if (at <= 0 || at == value.Length - 1 || value.IndexOf('@', at + 1) >= 0)
        {
            return false;
        }

        var domain = value[(at + 1)..];
        if (domain.StartsWith('.') || domain.EndsWith('.') || domain.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        return MailboxAddress.TryParse(value, out var parsed)
            && string.Equals(parsed.Address, value, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAbsoluteHttpUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static bool ContainsControlChars(string value) =>
        value.Any(c => c < 0x20 || c == 0x7F);
}
