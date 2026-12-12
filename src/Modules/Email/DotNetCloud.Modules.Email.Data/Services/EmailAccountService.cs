using System.Text.Json;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Errors;
using DotNetCloud.Modules.Email.Models;
using DotNetCloud.Modules.Email.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using IAuditLogger = DotNetCloud.Core.Capabilities.IAuditLogger;
using AuditEntry = DotNetCloud.Core.Capabilities.AuditEntry;
using AuditAction = DotNetCloud.Core.Capabilities.AuditAction;

namespace DotNetCloud.Modules.Email.Data.Services;

/// <summary>
/// Service implementation for managing email accounts.
/// </summary>
public sealed class EmailAccountService : IEmailAccountService
{
    private readonly EmailDbContext _db;
    private readonly EmailCredentialEncryptionService _encryption;
    private readonly IEnumerable<IEmailProvider> _providers;
    private readonly IAuditLogger _auditLogger;
    private readonly ILogger<EmailAccountService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="EmailAccountService"/> class.
    /// </summary>
    public EmailAccountService(
        EmailDbContext db,
        EmailCredentialEncryptionService encryption,
        IEnumerable<IEmailProvider> providers,
        IAuditLogger auditLogger,
        ILogger<EmailAccountService> logger)
    {
        _db = db;
        _encryption = encryption;
        _providers = providers;
        _auditLogger = auditLogger;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EmailAccount>> ListAsync(CallerContext caller, CancellationToken ct = default)
    {
        return await _db.EmailAccounts.AsNoTracking()
            .Where(a => a.OwnerId == caller.UserId)
            .OrderBy(a => a.DisplayName)
            .ToListAsync(ct);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EmailMailbox>> ListMailboxesAsync(Guid accountId, CallerContext caller, CancellationToken ct = default)
    {
        // Verify ownership
        var owns = await _db.EmailAccounts
            .AnyAsync(a => a.Id == accountId && a.OwnerId == caller.UserId, ct);

        if (!owns)
            throw new ValidationException(ErrorCodes.EmailAccountNotFound, "Email account not found.");

        // Parents must stay above their children: order by depth first, then the provider's sort
        // order and the name. A flat name order would render a subfolder above its parent.
        return await _db.EmailMailboxes.AsNoTracking()
            .Where(m => m.AccountId == accountId)
            .OrderBy(m => m.Depth)
            .ThenBy(m => m.SortOrder)
            .ThenBy(m => m.DisplayName)
            .ToListAsync(ct);
    }

    /// <inheritdoc />
    public async Task<EmailMailbox> CreateMailboxAsync(
        Guid accountId,
        CreateEmailMailboxRequest request,
        CallerContext caller,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var account = await _db.EmailAccounts
            .FirstOrDefaultAsync(a => a.Id == accountId && a.OwnerId == caller.UserId && !a.IsDeleted, ct)
            ?? throw new ValidationException(ErrorCodes.EmailAccountNotFound, "Email account not found.");

        EmailMailboxName.Validate(request.Name);
        var name = EmailMailboxName.Normalize(request.Name);

        EmailMailbox? parent = null;
        if (request.ParentMailboxId is { } parentId)
        {
            parent = await _db.EmailMailboxes
                .AsNoTracking()
                .FirstOrDefaultAsync(m => m.Id == parentId && m.AccountId == accountId, ct)
                ?? throw new ValidationException("parentMailboxId", "Parent folder not found.");
        }

        var provider = _providers.FirstOrDefault(p => p.ProviderType == account.ProviderType)
            ?? throw new ValidationException(
                ErrorCodes.EmailProviderError,
                "No provider is configured for this account.");

        var created = await provider.CreateMailboxAsync(account, parent?.ProviderId, name, ct);

        var duplicate = await _db.EmailMailboxes
            .AnyAsync(m => m.AccountId == accountId && m.ProviderId == created.ProviderId, ct);
        if (duplicate)
        {
            throw new EmailMailboxConflictException(created.ProviderId);
        }

        created.AccountId = accountId;
        _db.EmailMailboxes.Add(created);
        await _db.SaveChangesAsync(ct);

        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = caller,
            ModuleId = "dotnetcloud.email",
            Action = AuditAction.Create,
            EntityType = "EmailMailbox",
            EntityId = created.Id,
            Description = "create-email-mailbox",
        }, ct);

        _logger.LogInformation("Email mailbox created");
        return created;
    }

    /// <inheritdoc />
    public async Task<EmailAccount?> GetAsync(Guid id, CallerContext caller, CancellationToken ct = default)
    {
        return await _db.EmailAccounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == id && a.OwnerId == caller.UserId, ct);
    }

    private static readonly JsonSerializerOptions CredentialJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    /// <inheritdoc />
    public async Task<EmailAccount> CreateAsync(CreateEmailAccountRequest request, CallerContext caller, CancellationToken ct = default)
    {
        if (request.ProviderType == EmailProviderType.ImapSmtp && request.CredentialsJson is not null)
        {
            // Validate the endpoints only when the blob is an IMAP/SMTP credential object. Other
            // shapes stay opaque (and cannot reach a connection without failing to deserialize).
            ImapSmtpCredentials? credentials = null;
            try
            {
                credentials = JsonSerializer.Deserialize<ImapSmtpCredentials>(
                    request.CredentialsJson, CredentialJsonOptions);
            }
            catch (JsonException)
            {
                // Not an IMAP/SMTP credential object; leave it for the provider to reject.
            }

            if (credentials is not null)
                await EmailEndpointValidator.ValidateAsync(credentials, ct);
        }

        var account = new EmailAccount
        {
            OwnerId = caller.UserId,
            ProviderType = request.ProviderType,
            DisplayName = request.DisplayName,
            EmailAddress = request.EmailAddress,
            IsEnabled = true
        };

        if (request.CredentialsJson is not null)
        {
            var credentialBytes = System.Text.Encoding.UTF8.GetBytes(request.CredentialsJson);
            account.EncryptedCredentialBlob = _encryption.Protect(credentialBytes, caller.UserId);
        }

        _db.EmailAccounts.Add(account);
        await _db.SaveChangesAsync(ct);

        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = caller,
            ModuleId = "dotnetcloud.email",
            Action = AuditAction.Create,
            EntityType = "EmailAccount",
            EntityId = account.Id,
            Description = "create-email-account",
        }, ct);

        _logger.LogInformation("Email account created");
        return account;
    }

    /// <inheritdoc />
    public async Task<EmailAccount> UpdateAsync(Guid id, UpdateEmailAccountRequest request, CallerContext caller, CancellationToken ct = default)
    {
        var account = await _db.EmailAccounts
            .FirstOrDefaultAsync(a => a.Id == id && a.OwnerId == caller.UserId, ct)
            ?? throw new ValidationException(ErrorCodes.EmailAccountNotFound, "Email account not found.");

        if (request.DisplayName is not null)
            account.DisplayName = request.DisplayName;
        if (request.IsEnabled.HasValue)
            account.IsEnabled = request.IsEnabled.Value;
        account.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);
        _logger.LogInformation("Email account updated");
        return account;
    }

    /// <inheritdoc />
    public async Task DeleteAsync(Guid id, CallerContext caller, CancellationToken ct = default)
    {
        var account = await _db.EmailAccounts
            .FirstOrDefaultAsync(a => a.Id == id && a.OwnerId == caller.UserId, ct)
            ?? throw new ValidationException(ErrorCodes.EmailAccountNotFound, "Email account not found.");

        account.IsDeleted = true;
        account.DeletedAt = DateTime.UtcNow;
        account.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        _logger.LogInformation("Email account deleted");
    }
}
