using DotNetCloud.Core.DTOs;
using DotNetCloud.UI.Shared.Services;
using DotNetCloud.UI.Web.Client.Services;
using Microsoft.AspNetCore.Components;

namespace DotNetCloud.UI.Web.Client.Pages.Admin;

/// <summary>Code-behind for the <see cref="EmailNotifications"/> admin page.</summary>
public partial class EmailNotifications : ComponentBase
{
    [Inject] private DotNetCloudApiClient Api { get; set; } = default!;
    [Inject] private ToastService Toast { get; set; } = default!;

    private bool _loading = true;
    private bool _saving;
    private bool _testing;
    private string? _errorMessage;
    private string? _successMessage;
    private string? _validationMessage;

    private bool _enabled;
    private string _host = string.Empty;
    private int _port = 587;
    private string _security = "StartTls";
    private string _username = string.Empty;
    private string _password = string.Empty;
    private bool _clearPassword;
    private bool _hasPassword;
    private string _fromAddress = string.Empty;
    private string _fromName = "DotNetCloud";
    private string _baseUrl = string.Empty;
    private bool _notifySecurity = true;
    private bool _notifyUsers = true;
    private bool _notifyModules = true;
    private bool _notifySystem = true;
    private string _extraRecipients = string.Empty;
    private int _dailyRelayLimit = 500;
    private int _relaysUsedLast24Hours;
    private DateTime? _nextRelayFreeAtUtc;
    private bool _isConfigured;
    private AdminEmailTestResultDto? _lastTest;
    private AdminEmailSendErrorDto? _lastSendError;

    protected override async Task OnInitializedAsync()
    {
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _loading = true;
        _errorMessage = null;

        try
        {
            var settings = await Api.GetAdminEmailSettingsAsync();
            if (settings is null)
            {
                _errorMessage = "Failed to load the email notification settings.";
            }
            else
            {
                Populate(settings);
            }
        }
        catch
        {
            _errorMessage = "Failed to load the email notification settings.";
        }
        finally
        {
            _loading = false;
        }
    }

    private void Populate(AdminEmailSettingsDto settings)
    {
        _enabled = settings.Enabled;
        _host = settings.Host;
        _port = settings.Port;
        _security = string.IsNullOrWhiteSpace(settings.Security) ? "StartTls" : settings.Security;
        _username = settings.Username;
        _password = string.Empty;
        _clearPassword = false;
        _hasPassword = settings.HasPassword;
        _fromAddress = settings.FromAddress;
        _fromName = settings.FromName;
        _baseUrl = settings.BaseUrl;
        _notifySecurity = settings.NotifySecurity;
        _notifyUsers = settings.NotifyUsers;
        _notifyModules = settings.NotifyModules;
        _notifySystem = settings.NotifySystem;
        _extraRecipients = settings.ExtraRecipients;
        _dailyRelayLimit = settings.DailyRelayLimit;
        _relaysUsedLast24Hours = settings.RelaysUsedLast24Hours;
        _nextRelayFreeAtUtc = settings.NextRelayFreeAtUtc;
        _isConfigured = settings.IsConfigured;
        _lastTest = settings.LastTest;
        _lastSendError = settings.LastSendError;
    }

    private async Task SaveAsync()
    {
        _saving = true;
        _successMessage = null;
        _errorMessage = null;
        _validationMessage = Validate();

        if (_validationMessage is not null)
        {
            _saving = false;
            return;
        }

        try
        {
            var dto = new AdminEmailSettingsUpdateDto
            {
                Enabled = _enabled,
                Host = _host.Trim(),
                Port = _port,
                Security = _security,
                Username = _username.Trim(),
                Password = string.IsNullOrEmpty(_password) ? null : _password,
                ClearPassword = _clearPassword,
                FromAddress = _fromAddress.Trim(),
                FromName = _fromName.Trim(),
                BaseUrl = _baseUrl.Trim(),
                NotifySecurity = _notifySecurity,
                NotifyUsers = _notifyUsers,
                NotifyModules = _notifyModules,
                NotifySystem = _notifySystem,
                ExtraRecipients = _extraRecipients.Trim(),
                DailyRelayLimit = _dailyRelayLimit,
            };

            var (data, error) = await Api.UpdateAdminEmailSettingsAsync(dto);
            if (data is not null)
            {
                Populate(data);
                _successMessage = "Email notification settings saved.";
                Toast.ShowSuccess("Email notification settings saved.");
            }
            else
            {
                _errorMessage = error ?? "Failed to save the email notification settings.";
                Toast.ShowError(_errorMessage);
            }
        }
        catch
        {
            _errorMessage = "Failed to save the email notification settings.";
            Toast.ShowError(_errorMessage);
        }
        finally
        {
            _saving = false;
        }
    }

    private async Task SendTestAsync()
    {
        _testing = true;
        _errorMessage = null;
        _successMessage = null;

        try
        {
            var (result, error) = await Api.SendAdminEmailTestAsync();
            if (result is not null)
            {
                _lastTest = result;
                if (result.Success)
                {
                    _successMessage = result.Message;
                    Toast.ShowSuccess(result.Message);
                    await RefreshRelayUsageAsync();
                }
                else
                {
                    _errorMessage = result.Message;
                    Toast.ShowError(result.Message);
                }
            }
            else
            {
                _errorMessage = error ?? "The test email could not be sent.";
                Toast.ShowError(_errorMessage);
            }
        }
        catch
        {
            _errorMessage = "The test email could not be sent.";
            Toast.ShowError(_errorMessage);
        }
        finally
        {
            _testing = false;
        }
    }

    /// <summary>Refreshes only the relay usage counters without discarding unsaved form edits.</summary>
    private async Task RefreshRelayUsageAsync()
    {
        try
        {
            var settings = await Api.GetAdminEmailSettingsAsync();
            if (settings is not null)
            {
                _relaysUsedLast24Hours = settings.RelaysUsedLast24Hours;
                _nextRelayFreeAtUtc = settings.NextRelayFreeAtUtc;
            }
        }
        catch
        {
            // The usage counters are informational; a failed refresh must not hide the test result.
        }
    }

    /// <summary>Validates the form, returning a message on the first problem found.</summary>
    private string? Validate()
    {
        var host = _host.Trim();

        if (ContainsControlChars(host) || host.Any(char.IsWhiteSpace))
            return "The SMTP host must not contain whitespace or control characters.";

        if (host.Contains("://", StringComparison.Ordinal))
            return "The SMTP host must be a hostname, not a URL.";

        if (_enabled && host.Length == 0)
            return "An SMTP host is required when email notifications are enabled.";

        if (_port < 1 || _port > 65535)
            return "The SMTP port must be between 1 and 65535.";

        if (_dailyRelayLimit < 0 || _dailyRelayLimit > 100000)
            return "The daily relay limit must be between 0 and 100000 (0 = no limit).";

        if (_security is not ("StartTls" or "SslOnConnect" or "None"))
            return "The SMTP security mode must be StartTls, SslOnConnect or None.";

        if (_security == "None" && !string.IsNullOrWhiteSpace(_username))
            return "Security 'None' cannot be combined with an SMTP username.";

        if (ContainsControlChars(_fromName))
            return "The From name must not contain control characters.";

        var fromAddress = _fromAddress.Trim();
        if (_enabled && fromAddress.Length == 0)
            return "A From address is required when email notifications are enabled.";

        if (fromAddress.Length > 0 && !LooksLikeEmail(fromAddress))
            return "The From address is not a valid email address.";

        var baseUrl = _baseUrl.Trim();
        if (baseUrl.Length > 0
            && !(Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
                 && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)))
        {
            return "The base URL must be an absolute http(s) URL.";
        }

        foreach (var recipient in _extraRecipients.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!LooksLikeEmail(recipient))
                return "One or more extra recipients is not a valid email address.";
        }

        return null;
    }

    private static bool ContainsControlChars(string value) =>
        value.Any(c => c < 0x20 || c == 0x7F);

    private static bool LooksLikeEmail(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || ContainsControlChars(value))
            return false;

        var at = value.IndexOf('@');
        if (at <= 0 || at == value.Length - 1)
            return false;

        return value.IndexOf('@', at + 1) < 0
            && !value.Any(char.IsWhiteSpace);
    }
}
