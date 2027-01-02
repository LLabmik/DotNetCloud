using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Auth.Services;

/// <summary>
/// Resolves the administrator email recipients: active users in the
/// <see cref="SystemRoleNames.Administrator"/> role with a non-empty email address, plus the
/// configured extra mailboxes, case-insensitively de-duplicated.
/// </summary>
/// <remarks>
/// Registered as a singleton. The last successfully resolved list is kept in memory and used
/// when the database read throws (database outage path).
/// </remarks>
public sealed class AdminEmailRecipientResolver : IAdminEmailRecipientResolver
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IAdminEmailRuntimeSettingsProvider _settingsProvider;
    private readonly ILogger<AdminEmailRecipientResolver> _logger;

    private IReadOnlyList<AdminEmailRecipient>? _lastResolved;

    /// <summary>Initializes a new instance of <see cref="AdminEmailRecipientResolver"/>.</summary>
    public AdminEmailRecipientResolver(
        IServiceScopeFactory scopeFactory,
        IAdminEmailRuntimeSettingsProvider settingsProvider,
        ILogger<AdminEmailRecipientResolver> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _settingsProvider = settingsProvider ?? throw new ArgumentNullException(nameof(settingsProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AdminEmailRecipient>> ResolveAsync(CancellationToken cancellationToken = default)
    {
        var settings = await _settingsProvider.GetRuntimeAsync(cancellationToken);

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var admins = await userManager.GetUsersInRoleAsync(SystemRoleNames.Administrator);

            var recipients = new List<AdminEmailRecipient>();
            foreach (var admin in admins)
            {
                // EmailConfirmed is intentionally not required: many self-hosted installs never
                // verify mailbox ownership, and administrators still need the alerts.
                if (!admin.IsActive || string.IsNullOrWhiteSpace(admin.Email))
                {
                    continue;
                }

                recipients.Add(new AdminEmailRecipient(admin.Id, admin.Email.Trim()));
            }

            foreach (var extra in settings.ExtraRecipients)
            {
                recipients.Add(new AdminEmailRecipient(null, extra));
            }

            var deduped = Dedupe(recipients);
            _lastResolved = deduped;
            return deduped;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Administrator email recipients could not be resolved from the database ({ErrorType}); using the last known list.",
                ex.GetType().Name);

            return _lastResolved ?? [];
        }
    }

    private static IReadOnlyList<AdminEmailRecipient> Dedupe(IEnumerable<AdminEmailRecipient> recipients)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<AdminEmailRecipient>();
        foreach (var recipient in recipients)
        {
            if (string.IsNullOrWhiteSpace(recipient.Email))
            {
                continue;
            }

            if (seen.Add(recipient.Email.Trim()))
            {
                result.Add(recipient with { Email = recipient.Email.Trim() });
            }
        }

        return result;
    }
}
