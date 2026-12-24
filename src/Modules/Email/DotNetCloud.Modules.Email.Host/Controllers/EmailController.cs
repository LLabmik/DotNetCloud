using DotNetCloud.Core;
using DotNetCloud.Core.Errors;
using DotNetCloud.Core.Security;
using DotNetCloud.Modules.Email.Data;
using DotNetCloud.Modules.Email.Data.Services;
using DotNetCloud.Modules.Email.Models;
using DotNetCloud.Modules.Email.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DotNetCloud.Modules.Email.Host.Controllers;

/// <summary>
/// REST API controller for Email module endpoints.
/// </summary>
[Route("api/v1/email")]
public class EmailController : EmailControllerBase
{
    private readonly IEmailAccountService _accountService;
    private readonly IEmailRuleService _ruleService;
    private readonly IEmailSendService _sendService;
    private readonly IEmailSyncService _syncService;
    private readonly IAttachmentStorage _attachmentStorage;
    private readonly IFileValidationService _fileValidation;
    private readonly IEnumerable<IEmailProvider> _providers;
    private readonly EmailDbContext _db;
    private readonly ILogger<EmailController> _logger;
    private readonly IIdleWatchRegistry? _idleWatcher;

    /// <summary>
    /// Initializes a new instance of the <see cref="EmailController"/> class.
    /// </summary>
    public EmailController(
        IEmailAccountService accountService,
        IEmailRuleService ruleService,
        IEmailSendService sendService,
        IEmailSyncService syncService,
        IAttachmentStorage attachmentStorage,
        IFileValidationService fileValidation,
        IEnumerable<IEmailProvider> providers,
        EmailDbContext db,
        ILogger<EmailController> logger,
        IIdleWatchRegistry? idleWatcher = null)
    {
        _accountService = accountService;
        _ruleService = ruleService;
        _sendService = sendService;
        _syncService = syncService;
        _attachmentStorage = attachmentStorage;
        _fileValidation = fileValidation;
        _providers = providers;
        _db = db;
        _logger = logger;
        _idleWatcher = idleWatcher;
    }

    // ── Accounts ───────────────────────────────────────────

    /// <summary>Lists email accounts for the authenticated user.</summary>
    [HttpGet("accounts")]
    public async Task<IActionResult> ListAccounts()
    {
        try
        {
            var caller = GetAuthenticatedCaller();
            var accounts = await _accountService.ListAsync(caller);
            var response = accounts.Select(WithIdleState).ToList();
            return Ok(Envelope(response));
        }
        catch (ValidationException ex)
        {
            return BadRequest(ErrorEnvelope(ex.ErrorCode, ex.Message));
        }
    }

    /// <summary>Gets an email account by ID.</summary>
    [HttpGet("accounts/{id:guid}")]
    public async Task<IActionResult> GetAccount(Guid id)
    {
        try
        {
            var caller = GetAuthenticatedCaller();
            var account = await _accountService.GetAsync(id, caller);
            if (account is null)
                return NotFound(ErrorEnvelope(ErrorCodes.EmailAccountNotFound, "Email account not found."));
            return Ok(Envelope(WithIdleState(account)));
        }
        catch (ValidationException ex)
        {
            return BadRequest(ErrorEnvelope(ex.ErrorCode, ex.Message));
        }
    }

    /// <summary>
    /// Copies the account with its live IDLE-watch state. The flag is runtime state (which server
    /// is being pushed over IDLE right now), not a stored column, so it is filled in per response.
    /// </summary>
    private EmailAccount WithIdleState(EmailAccount account) => new()
    {
        Id = account.Id,
        OwnerId = account.OwnerId,
        ProviderType = account.ProviderType,
        DisplayName = account.DisplayName,
        EmailAddress = account.EmailAddress,
        EncryptedCredentialBlob = account.EncryptedCredentialBlob,
        SyncStateJson = account.SyncStateJson,
        IsEnabled = account.IsEnabled,
        IsDeleted = account.IsDeleted,
        DeletedAt = account.DeletedAt,
        CreatedAt = account.CreatedAt,
        UpdatedAt = account.UpdatedAt,
        IsIdleWatched = _idleWatcher?.IsWatching(account.Id) ?? false,
        Mailboxes = account.Mailboxes,
    };

    /// <summary>Creates a new email account.</summary>
    [HttpPost("accounts")]
    public async Task<IActionResult> CreateAccount([FromBody] CreateEmailAccountRequest request)
    {
        try
        {
            var caller = GetAuthenticatedCaller();
            var account = await _accountService.CreateAsync(request, caller);
            return CreatedAtAction(nameof(GetAccount), new { id = account.Id }, Envelope(account));
        }
        catch (ValidationException ex)
        {
            return BadRequest(ErrorEnvelope(ex.ErrorCode, ex.Message));
        }
    }

    /// <summary>Updates an email account.</summary>
    [HttpPatch("accounts/{id:guid}")]
    public async Task<IActionResult> UpdateAccount(Guid id, [FromBody] UpdateEmailAccountRequest request)
    {
        try
        {
            var caller = GetAuthenticatedCaller();
            var account = await _accountService.UpdateAsync(id, request, caller);
            return Ok(Envelope(account));
        }
        catch (ValidationException ex)
        {
            return ex.ErrorCode switch
            {
                ErrorCodes.EmailAccountNotFound => NotFound(ErrorEnvelope(ex.ErrorCode, ex.Message)),
                _ => BadRequest(ErrorEnvelope(ex.ErrorCode, ex.Message))
            };
        }
    }

    /// <summary>Deletes an email account.</summary>
    [HttpDelete("accounts/{id:guid}")]
    public async Task<IActionResult> DeleteAccount(Guid id)
    {
        try
        {
            var caller = GetAuthenticatedCaller();
            await _accountService.DeleteAsync(id, caller);
            return NoContent();
        }
        catch (ValidationException ex)
        {
            return ex.ErrorCode switch
            {
                ErrorCodes.EmailAccountNotFound => NotFound(ErrorEnvelope(ex.ErrorCode, ex.Message)),
                _ => BadRequest(ErrorEnvelope(ex.ErrorCode, ex.Message))
            };
        }
    }

    // ── Send ───────────────────────────────────────────────

    /// <summary>Sends an email from the specified account.</summary>
    [HttpPost("accounts/{id:guid}/send")]
    public async Task<IActionResult> Send(Guid id, [FromBody] EmailSendRequest request)
    {
        _logger.LogInformation(
            "Mail send requested with {RecipientCount} recipient(s)",
            request.To?.Count ?? 0);
        try
        {
            var caller = GetAuthenticatedCaller();
            await _sendService.SendAsync(id, request, caller);
            return Ok(Envelope(new { sent = true }));
        }
        catch (ValidationException ex)
        {
            return ex.ErrorCode switch
            {
                ErrorCodes.EmailAccountNotFound => NotFound(ErrorEnvelope(ex.ErrorCode, ex.Message)),
                _ => BadRequest(ErrorEnvelope(ex.ErrorCode, ex.Message))
            };
        }
    }

    // ── Sync ───────────────────────────────────────────────

    /// <summary>Triggers a manual sync for an account.</summary>
    [HttpPost("accounts/{id:guid}/sync")]
    public async Task<IActionResult> SyncAccount(Guid id)
    {
        try
        {
            // The account id alone must not be enough: the sync runs as the authenticated user, and
            // the account has to belong to them.
            var caller = GetAuthenticatedCaller();

            if (!await _syncService.SyncAccountAsync(id, caller.UserId))
            {
                var status = await _syncService.GetSyncStatusAsync(id);
                if (status is { Status: "Failed" })
                {
                    return StatusCode(502, ErrorEnvelope(
                        ErrorCodes.EmailSyncFailed,
                        status.ErrorMessage ?? "Mailbox sync failed."));
                }

                return NotFound(ErrorEnvelope(
                    ErrorCodes.EmailAccountNotFound, "Email account not found."));
            }

            return Ok(Envelope(new { syncing = true }));
        }
        catch (ValidationException ex)
        {
            return BadRequest(ErrorEnvelope(ex.ErrorCode, ex.Message));
        }
    }

    // ── Mailboxes ──────────────────────────────────────────

    /// <summary>Lists mailboxes for an email account.</summary>
    [HttpGet("accounts/{id:guid}/mailboxes")]
    public async Task<IActionResult> ListMailboxes(Guid id)
    {
        try
        {
            var caller = GetAuthenticatedCaller();
            var mailboxes = await _accountService.ListMailboxesAsync(id, caller);
            return Ok(Envelope(mailboxes));
        }
        catch (ValidationException ex)
        {
            return ex.ErrorCode switch
            {
                ErrorCodes.EmailAccountNotFound => NotFound(ErrorEnvelope(ex.ErrorCode, ex.Message)),
                _ => BadRequest(ErrorEnvelope(ex.ErrorCode, ex.Message))
            };
        }
    }

    /// <summary>Creates a folder (or a subfolder) for an email account.</summary>
    /// <remarks>
    /// The account, the parent and the name are checked here so the endpoint can answer the
    /// documented statuses (404 for an unknown account or parent, 400 for an unusable name) before a
    /// provider connection is opened. A provider-side duplicate is reported as 409.
    /// </remarks>
    [HttpPost("accounts/{id:guid}/mailboxes")]
    public async Task<IActionResult> CreateMailbox(Guid id, [FromBody] CreateEmailMailboxRequest request)
    {
        var caller = GetAuthenticatedCaller();

        var ownsAccount = await _db.EmailAccounts
            .AsNoTracking()
            .AnyAsync(a => a.Id == id && a.OwnerId == caller.UserId && !a.IsDeleted);

        if (!ownsAccount)
            return NotFound(ErrorEnvelope(ErrorCodes.EmailAccountNotFound, "Email account not found."));

        if (!EmailMailboxName.IsValid(request.Name))
        {
            return BadRequest(ErrorEnvelope(
                ErrorCodes.EmailMailboxInvalidName,
                "Folder names cannot be empty, longer than 200 characters, or contain slashes or control characters."));
        }

        if (request.ParentMailboxId is { } parentId)
        {
            var parentExists = await _db.EmailMailboxes
                .AsNoTracking()
                .AnyAsync(m => m.Id == parentId && m.AccountId == id);

            if (!parentExists)
                return NotFound(ErrorEnvelope(ErrorCodes.EmailMailboxNotFound, "Parent folder not found."));
        }

        try
        {
            var mailbox = await _accountService.CreateMailboxAsync(id, request, caller);
            return CreatedAtAction(nameof(ListMailboxes), new { id }, Envelope(mailbox));
        }
        catch (EmailMailboxConflictException ex)
        {
            return Conflict(ErrorEnvelope(ErrorCodes.EmailMailboxAlreadyExists, ex.Message));
        }
        catch (ValidationException ex)
        {
            return BadRequest(ErrorEnvelope(ex.ErrorCode, ex.Message));
        }
    }

    // ── Threads ────────────────────────────────────────────

    /// <summary>Lists threads for a mailbox.</summary>
    [HttpGet("accounts/{id:guid}/mailboxes/{mailboxId:guid}/threads")]
    public async Task<IActionResult> ListThreads(Guid id, Guid mailboxId)
    {
        try
        {
            var caller = GetAuthenticatedCaller();

            // Verify account ownership
            var account = await _db.EmailAccounts
                .AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == id && a.OwnerId == caller.UserId);

            if (account is null)
                return NotFound(ErrorEnvelope(ErrorCodes.EmailAccountNotFound, "Email account not found."));

            // Find threads that have at least one message in this mailbox
            var threadIdsInMailbox = await _db.EmailMessages
                .AsNoTracking()
                .Where(m => m.MailboxId == mailboxId && m.AccountId == id)
                .Select(m => m.ThreadId)
                .Distinct()
                .ToListAsync();

            var threads = await _db.EmailThreads
                .AsNoTracking()
                .Where(t => threadIdsInMailbox.Contains(t.Id))
                .OrderByDescending(t => t.LastMessageAt)
                .Take(100)
                .ToListAsync();

            // Determine mailbox type for display logic
            var mailbox = await _db.EmailMailboxes
                .AsNoTracking()
                .FirstOrDefaultAsync(m => m.Id == mailboxId);
            var isSentMailbox = mailbox is not null &&
                (mailbox.SyncFlags & (int)MailboxFlags.Sent) != 0;

            // For threads with empty ParticipantsJson (existing data before sync fix),
            // compute participants from the latest message in this mailbox
            var emptyThreads = threads.Where(t => t.ParticipantsJson is "[]" or null).ToList();
            if (emptyThreads.Count > 0)
            {
                var emptyThreadIds = emptyThreads.Select(t => t.Id).ToList();
                var latestMessages = await _db.EmailMessages
                    .AsNoTracking()
                    .Where(m => emptyThreadIds.Contains(m.ThreadId) && m.MailboxId == mailboxId)
                    .GroupBy(m => m.ThreadId)
                    .Select(g => new
                    {
                        ThreadId = g.Key,
                        FromJson = g.OrderByDescending(m => m.DateReceived ?? m.CreatedAt)
                            .Select(m => m.FromJson).FirstOrDefault(),
                        ToJson = g.OrderByDescending(m => m.DateReceived ?? m.CreatedAt)
                            .Select(m => m.ToJson).FirstOrDefault()
                    })
                    .ToListAsync();

                foreach (var thread in emptyThreads)
                {
                    var msg = latestMessages.FirstOrDefault(x => x.ThreadId == thread.Id);
                    if (msg is not null)
                    {
                        // Sent mailbox → show recipients; otherwise show sender
                        thread.ParticipantsJson = isSentMailbox
                            ? (msg.ToJson ?? msg.FromJson ?? "[]")
                            : (msg.FromJson ?? msg.ToJson ?? "[]");
                    }
                }
            }

            // For Sent mailbox, also override already-populated threads to show recipients
            if (isSentMailbox)
            {
                var populatedThreadIds = threads.Where(t => t.ParticipantsJson is not "[]" and not null)
                    .Select(t => t.Id).ToList();
                if (populatedThreadIds.Count > 0)
                {
                    var latestToJson = await _db.EmailMessages
                        .AsNoTracking()
                        .Where(m => populatedThreadIds.Contains(m.ThreadId) && m.MailboxId == mailboxId)
                        .GroupBy(m => m.ThreadId)
                        .Select(g => new
                        {
                            ThreadId = g.Key,
                            ToJson = g.OrderByDescending(m => m.DateReceived ?? m.CreatedAt)
                                .Select(m => m.ToJson)
                                .FirstOrDefault()
                        })
                        .ToDictionaryAsync(k => k.ThreadId, v => v.ToJson);
                    foreach (var thread in threads)
                    {
                        if (latestToJson.TryGetValue(thread.Id, out var toJson) && toJson is not null && toJson != "[]")
                        {
                            thread.ParticipantsJson = toJson;
                        }
                    }
                }
            }

            return Ok(Envelope(threads));
        }
        catch (ValidationException ex)
        {
            return BadRequest(ErrorEnvelope(ex.ErrorCode, ex.Message));
        }
    }

    /// <summary>Lists messages in a thread.</summary>
    [HttpGet("threads/{threadId:guid}/messages")]
    public async Task<IActionResult> ListThreadMessages(Guid threadId)
    {
        try
        {
            var caller = GetAuthenticatedCaller();

            var thread = await _db.EmailThreads
                .AsNoTracking()
                .FirstOrDefaultAsync(t => t.Id == threadId);

            if (thread is null)
                return NotFound(ErrorEnvelope("thread_not_found", "Thread not found."));

            var account = await _db.EmailAccounts
                .AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == thread.AccountId && a.OwnerId == caller.UserId);

            if (account is null)
                return NotFound(ErrorEnvelope(ErrorCodes.EmailAccountNotFound, "Email account not found."));

            var messages = await _db.EmailMessages
                .AsNoTracking()
                .Include(m => m.Attachments)
                .Where(m => m.ThreadId == threadId)
                .OrderBy(m => m.DateReceived)
                .ToListAsync();

            return Ok(Envelope(messages));
        }
        catch (ValidationException ex)
        {
            return BadRequest(ErrorEnvelope(ex.ErrorCode, ex.Message));
        }
    }

    /// <summary>Gets the full HTML body of a message.</summary>
    [HttpGet("messages/{messageId:guid}/body")]
    public async Task<IActionResult> GetMessageBody(Guid messageId)
    {
        try
        {
            var caller = GetAuthenticatedCaller();

            var message = await _db.EmailMessages
                .AsNoTracking()
                .FirstOrDefaultAsync(m => m.Id == messageId);

            if (message is null)
                return NotFound(ErrorEnvelope("message_not_found", "Message not found."));

            var account = await _db.EmailAccounts
                .AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == message.AccountId && a.OwnerId == caller.UserId);

            if (account is null)
                return NotFound(ErrorEnvelope(ErrorCodes.EmailAccountNotFound, "Email account not found."));

            return Ok(Envelope(new { bodyHtml = message.BodyHtml ?? "" }));
        }
        catch (ValidationException ex)
        {
            return BadRequest(ErrorEnvelope(ex.ErrorCode, ex.Message));
        }
    }

    // ── Rules ──────────────────────────────────────────────

    /// <summary>Lists email rules for the authenticated user.</summary>
    [HttpGet("rules")]
    public async Task<IActionResult> ListRules([FromQuery] Guid? accountId)
    {
        try
        {
            var caller = GetAuthenticatedCaller();
            var rules = await _ruleService.ListAsync(caller, accountId);
            return Ok(Envelope(rules));
        }
        catch (ValidationException ex)
        {
            return BadRequest(ErrorEnvelope(ex.ErrorCode, ex.Message));
        }
    }

    /// <summary>Gets an email rule by ID.</summary>
    [HttpGet("rules/{id:guid}")]
    public async Task<IActionResult> GetRule(Guid id)
    {
        try
        {
            var caller = GetAuthenticatedCaller();
            var rule = await _ruleService.GetAsync(id, caller);
            if (rule is null)
                return NotFound(ErrorEnvelope(ErrorCodes.EmailRuleNotFound, "Email rule not found."));
            return Ok(Envelope(rule));
        }
        catch (ValidationException ex)
        {
            return BadRequest(ErrorEnvelope(ex.ErrorCode, ex.Message));
        }
    }

    /// <summary>Creates a new email rule.</summary>
    [HttpPost("rules")]
    public async Task<IActionResult> CreateRule([FromBody] CreateEmailRuleRequest request)
    {
        try
        {
            var caller = GetAuthenticatedCaller();
            var rule = await _ruleService.CreateAsync(request, caller);
            return CreatedAtAction(nameof(GetRule), new { id = rule.Id }, Envelope(rule));
        }
        catch (ValidationException ex)
        {
            return BadRequest(ErrorEnvelope(ex.ErrorCode, ex.Message));
        }
    }

    /// <summary>Updates an email rule.</summary>
    [HttpPut("rules/{id:guid}")]
    public async Task<IActionResult> UpdateRule(Guid id, [FromBody] UpdateEmailRuleRequest request)
    {
        try
        {
            var caller = GetAuthenticatedCaller();
            var rule = await _ruleService.UpdateAsync(id, request, caller);
            return Ok(Envelope(rule));
        }
        catch (ValidationException ex)
        {
            return ex.ErrorCode switch
            {
                ErrorCodes.EmailRuleNotFound => NotFound(ErrorEnvelope(ex.ErrorCode, ex.Message)),
                _ => BadRequest(ErrorEnvelope(ex.ErrorCode, ex.Message))
            };
        }
    }

    /// <summary>Deletes an email rule.</summary>
    [HttpDelete("rules/{id:guid}")]
    public async Task<IActionResult> DeleteRule(Guid id)
    {
        try
        {
            var caller = GetAuthenticatedCaller();
            await _ruleService.DeleteAsync(id, caller);
            return NoContent();
        }
        catch (ValidationException ex)
        {
            return ex.ErrorCode switch
            {
                ErrorCodes.EmailRuleNotFound => NotFound(ErrorEnvelope(ex.ErrorCode, ex.Message)),
                _ => BadRequest(ErrorEnvelope(ex.ErrorCode, ex.Message))
            };
        }
    }

    /// <summary>Manually runs all enabled rules.</summary>
    [HttpPost("rules/run")]
    public async Task<IActionResult> RunRules([FromQuery] Guid? accountId, [FromQuery] Guid? mailboxId)
    {
        try
        {
            var caller = GetAuthenticatedCaller();
            var count = await _ruleService.RunRulesAsync(caller, accountId, mailboxId);
            return Ok(Envelope(new { executed = count }));
        }
        catch (ValidationException ex)
        {
            return BadRequest(ErrorEnvelope(ex.ErrorCode, ex.Message));
        }
    }

    // ── Attachments ─────────────────────────────────────────

    /// <summary>Downloads an attachment by ID.</summary>
    [HttpGet("attachments/{attachmentId:guid}/download")]
    public async Task<IActionResult> DownloadAttachment(Guid attachmentId, [FromQuery] bool inline = false)
    {
        try
        {
            var caller = GetAuthenticatedCaller();

            var attachment = await _db.EmailAttachments
                .AsNoTracking()
                .Include(a => a.Message)
                .FirstOrDefaultAsync(a => a.Id == attachmentId);

            if (attachment is null)
                return NotFound(ErrorEnvelope("attachment_not_found", "Attachment not found."));

            // Verify caller ownership via the parent account
            var account = await _db.EmailAccounts
                .AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == attachment.Message!.AccountId && a.OwnerId == caller.UserId);

            if (account is null)
                return Forbid();

            if (string.IsNullOrWhiteSpace(attachment.StorageKey))
                return NotFound(ErrorEnvelope("attachment_not_stored",
                    "This attachment was synced before content storage was implemented. Please re-sync the account."));

            var stream = await _attachmentStorage.OpenReadAsync(attachment.StorageKey, HttpContext.RequestAborted);
            if (stream is null)
                return NotFound(ErrorEnvelope("attachment_not_found", "Attachment content not found on disk."));

            var disposition = inline ? "inline" : "attachment";
            Response.Headers.Append("Content-Disposition", $"{disposition}; filename=\"{attachment.FileName}\"");

            return File(stream, attachment.ContentType, attachment.FileName);
        }
        catch (ValidationException ex)
        {
            return BadRequest(ErrorEnvelope(ex.ErrorCode, ex.Message));
        }
    }

    /// <summary>Request body for marking a message read or unread.</summary>
    public sealed record SetMessageReadRequest(bool IsRead);

    /// <summary>Marks a message read or unread on the mail server and in the local mailbox.</summary>
    [HttpPatch("messages/{id:guid}/read")]
    public async Task<IActionResult> SetMessageRead(Guid id, [FromBody] SetMessageReadRequest request)
    {
        try
        {
            var caller = GetAuthenticatedCaller();
            var message = await _db.EmailMessages
                .FirstOrDefaultAsync(m => m.Id == id && !m.IsDeleted);

            if (message is null)
                return NotFound(ErrorEnvelope("message_not_found", "Message not found."));

            var account = await _db.EmailAccounts
                .FirstOrDefaultAsync(a => a.Id == message.AccountId && a.OwnerId == caller.UserId);

            if (account is null)
                return NotFound(ErrorEnvelope(ErrorCodes.EmailAccountNotFound, "Message not found."));

            var mailbox = message.MailboxId is Guid mailboxId
                ? await _db.EmailMailboxes.AsNoTracking().FirstOrDefaultAsync(m => m.Id == mailboxId)
                : null;

            var provider = _providers.FirstOrDefault(p => p.ProviderType == account.ProviderType);
            if (provider is not null)
            {
                await provider.ApplyActionsAsync(
                    account,
                    [
                        new EmailAction
                        {
                            ActionType = request.IsRead
                                ? EmailRuleActionType.MarkRead
                                : EmailRuleActionType.MarkUnread,
                            MessageProviderIds = [message.ProviderMessageId],
                            MailboxProviderId = mailbox?.ProviderId
                        }
                    ]);
            }

            message.IsRead = request.IsRead;
            message.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(HttpContext.RequestAborted);

            return Ok(Envelope(new { message.Id, message.IsRead }));
        }
        catch (ValidationException ex)
        {
            return BadRequest(ErrorEnvelope(ex.ErrorCode, ex.Message));
        }
    }

    /// <summary>Moves every message in a thread to the Trash folder.</summary>
    [HttpDelete("threads/{threadId:guid}")]
    public async Task<IActionResult> DeleteThread(Guid threadId)
    {
        try
        {
            var caller = GetAuthenticatedCaller();

            var thread = await _db.EmailThreads
                .AsNoTracking()
                .FirstOrDefaultAsync(t => t.Id == threadId);

            if (thread is null)
                return NotFound(ErrorEnvelope("thread_not_found", "Thread not found."));

            var account = await _db.EmailAccounts
                .FirstOrDefaultAsync(a => a.Id == thread.AccountId && a.OwnerId == caller.UserId && !a.IsDeleted);

            if (account is null)
                return NotFound(ErrorEnvelope(ErrorCodes.EmailAccountNotFound, "Email account not found."));

            var messages = await _db.EmailMessages
                .Where(m => m.ThreadId == threadId)
                .ToListAsync(HttpContext.RequestAborted);

            if (messages.Count == 0)
                return NotFound(ErrorEnvelope("message_not_found", "Message not found."));

            var mailboxes = await _db.EmailMailboxes
                .AsNoTracking()
                .Where(m => m.AccountId == account.Id)
                .ToListAsync(HttpContext.RequestAborted);

            var trash = mailboxes.FirstOrDefault(m => (m.SyncFlags & (int)MailboxFlags.Trash) != 0);

            var provider = _providers.FirstOrDefault(p => p.ProviderType == account.ProviderType);
            if (provider is not null)
            {
                var mailboxProviderIds = mailboxes.ToDictionary(m => m.Id, m => m.ProviderId);
                var actions = messages
                    .Where(m => m.MailboxId is { } mailboxId
                        && mailboxProviderIds.ContainsKey(mailboxId)
                        && !string.IsNullOrWhiteSpace(m.ProviderMessageId))
                    .GroupBy(m => mailboxProviderIds[m.MailboxId!.Value])
                    .Select(group => new EmailAction
                    {
                        ActionType = EmailRuleActionType.Delete,
                        MessageProviderIds = [.. group.Select(m => m.ProviderMessageId)],
                        MailboxProviderId = group.Key,
                    })
                    .ToList();

                if (actions.Count > 0)
                    await provider.ApplyActionsAsync(account, actions, HttpContext.RequestAborted);
            }

            foreach (var message in messages)
            {
                if (trash is not null && message.MailboxId != trash.Id)
                {
                    message.MailboxId = trash.Id;
                }
                else
                {
                    // Already in Trash (or the account has no Trash folder): the provider removed
                    // the message outright, so the local row goes too.
                    message.IsDeleted = true;
                }

                message.UpdatedAt = DateTime.UtcNow;
            }

            await _db.SaveChangesAsync(HttpContext.RequestAborted);

            return NoContent();
        }
        catch (ValidationException ex)
        {
            return BadRequest(ErrorEnvelope(ex.ErrorCode, ex.Message));
        }
    }

    /// <summary>Permanently deletes every message in the Trash or Spam folder.</summary>
    /// <remarks>
    /// Only the Trash and Spam folders can be emptied: emptying a normal folder or Inbox must go
    /// through moving messages to Trash first. The provider is asked to delete the messages before
    /// the local rows are soft-deleted, so a failed server call leaves the folder intact locally too.
    /// </remarks>
    [HttpDelete("accounts/{id:guid}/mailboxes/{mailboxId:guid}/messages")]
    public async Task<IActionResult> EmptyMailbox(Guid id, Guid mailboxId)
    {
        var caller = GetAuthenticatedCaller();

        var account = await _db.EmailAccounts
            .FirstOrDefaultAsync(a => a.Id == id && a.OwnerId == caller.UserId && !a.IsDeleted);

        if (account is null)
            return NotFound(ErrorEnvelope(ErrorCodes.EmailAccountNotFound, "Email account not found."));

        var mailbox = await _db.EmailMailboxes
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.Id == mailboxId && m.AccountId == id);

        if (mailbox is null)
            return NotFound(ErrorEnvelope(ErrorCodes.EmailMailboxNotFound, "Email folder not found."));

        const int emptyableFlags = (int)MailboxFlags.Trash | (int)MailboxFlags.Spam;
        if ((mailbox.SyncFlags & emptyableFlags) == 0)
        {
            return BadRequest(ErrorEnvelope(
                "mailbox_not_emptyable",
                "Only the Trash and Spam folders can be emptied."));
        }

        var provider = _providers.FirstOrDefault(p => p.ProviderType == account.ProviderType);
        if (provider is not null)
            await provider.EmptyMailboxAsync(account, mailbox, HttpContext.RequestAborted);

        var messages = await _db.EmailMessages
            .Where(m => m.AccountId == id && m.MailboxId == mailboxId)
            .ToListAsync(HttpContext.RequestAborted);

        foreach (var message in messages)
        {
            message.IsDeleted = true;
            message.UpdatedAt = DateTime.UtcNow;
        }

        await _db.SaveChangesAsync(HttpContext.RequestAborted);

        return Ok(Envelope(new { deleted = messages.Count }));
    }

    /// <summary>Uploads a temporary attachment for use in compose. Stores via IAttachmentStorage.</summary>
    [HttpPost("upload-attachment")]
    [RequestSizeLimit(26 * 1024 * 1024)] // 26 MB (slightly above 25 MB limit to allow header overhead)
    [RequestFormLimits(MultipartBodyLengthLimit = 26 * 1024 * 1024)]
    public async Task<IActionResult> UploadAttachment(IFormFile file)
    {
        try
        {
            if (file is null || file.Length == 0)
                return BadRequest(ErrorEnvelope("no_file", "No file provided."));

            var validation = _fileValidation.Validate(file, AllowedFileTypes.EmailAttachmentTypes);
            if (!validation.IsValid)
                return BadRequest(ErrorEnvelope(validation.ErrorCode!, validation.ErrorMessage!));

            await using var stream = file.OpenReadStream();
            var sanitizedName = _fileValidation.SanitizeFileName(file.FileName);
            var result = await _attachmentStorage.StoreAsync(stream, sanitizedName, file.ContentType, HttpContext.RequestAborted);

            return Ok(Envelope(new
            {
                storageKey = result.StorageKey,
                fileName = sanitizedName,
                contentType = file.ContentType,
                size = result.Size,
                contentHash = result.ContentHash
            }));
        }
        catch (ValidationException ex)
        {
            return BadRequest(ErrorEnvelope(ex.ErrorCode, ex.Message));
        }
    }

}
