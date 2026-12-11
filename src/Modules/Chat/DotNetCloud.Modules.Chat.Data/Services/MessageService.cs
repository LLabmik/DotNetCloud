using DotNetCloud.Core;
using DotNetCloud.Core.Authorization;
using ForbiddenException = DotNetCloud.Core.Errors.ForbiddenException;
using NotFoundException = DotNetCloud.Core.Errors.NotFoundException;
using DotNetCloud.Core.Events;
using DotNetCloud.Core.Events.Search;
using DotNetCloud.Modules.Chat.DTOs;
using DotNetCloud.Modules.Chat.Events;
using DotNetCloud.Modules.Chat.Models;
using DotNetCloud.Modules.Chat.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using IAuditLogger = DotNetCloud.Core.Capabilities.IAuditLogger;
using AuditEntry = DotNetCloud.Core.Capabilities.AuditEntry;
using AuditAction = DotNetCloud.Core.Capabilities.AuditAction;
using IUserDirectory = DotNetCloud.Core.Capabilities.IUserDirectory;

namespace DotNetCloud.Modules.Chat.Data.Services;

/// <summary>
/// Manages chat messages: sending, editing, deleting, searching, and mention parsing.
/// </summary>
internal sealed class MessageService : IMessageService
{
    /// <summary>Settings used when no <see cref="IChatSettingsProvider"/> is available (tests, standalone wiring).</summary>
    private static readonly ChatSettings FallbackSettings = new ChatSettings().Normalized();

    private readonly ChatDbContext _db;
    private readonly IEventBus _eventBus;
    private readonly IAuditLogger _auditLogger;
    private readonly IUserDirectory? _userDirectory;
    private readonly IMentionNotificationService? _mentionNotifier;
    private readonly IUserBlockService? _userBlockService;
    private readonly ILinkPreviewService? _linkPreviewService;
    private readonly IChatSettingsProvider? _settingsProvider;
    private readonly IChatMessageExpiryService? _expiryService;
    private readonly ILogger<MessageService> _logger;

    public MessageService(
        ChatDbContext db,
        IEventBus eventBus,
        IAuditLogger auditLogger,
        ILogger<MessageService> logger,
        IUserDirectory? userDirectory = null,
        IMentionNotificationService? mentionNotifier = null,
        IUserBlockService? userBlockService = null,
        ILinkPreviewService? linkPreviewService = null,
        IChatSettingsProvider? settingsProvider = null,
        IChatMessageExpiryService? expiryService = null)
    {
        _db = db;
        _eventBus = eventBus;
        _auditLogger = auditLogger;
        _logger = logger;
        _userDirectory = userDirectory;
        _mentionNotifier = mentionNotifier;
        _userBlockService = userBlockService;
        _linkPreviewService = linkPreviewService;
        _settingsProvider = settingsProvider;
        _expiryService = expiryService;
    }

    /// <inheritdoc />
    public async Task<MessageDto> SendMessageAsync(Guid channelId, SendMessageDto dto, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dto);

        // Authorisation comes first. Retention below deletes messages, so a caller who is not a
        // member must be refused before any of that runs (it used to run before the check and a
        // non-member could purge a channel's history with one rejected request).
        var isMember = await _db.ChannelMembers
            .AnyAsync(m => m.ChannelId == channelId && m.UserId == caller.UserId, cancellationToken);

        if (!isMember)
            throw new UnauthorizedAccessException($"User {caller.UserId} is not a member of channel {channelId}.");

        var hasAttachments = dto.Attachments is { Count: > 0 };
        if (string.IsNullOrWhiteSpace(dto.Content) && !hasAttachments)
            throw new ArgumentException("Message content or at least one attachment is required.", nameof(dto));

        // Administrator-configured limits are enforced before anything is persisted. The
        // per-channel message cap is NOT enforced here: a channel that reaches it stays
        // writable and the retention sweep expires its oldest messages instead.
        var settings = await ResolveSettingsAsync(cancellationToken);
        ValidateMessageContent(settings, dto.Content);

        if (hasAttachments)
        {
            var attachments = dto.Attachments!;
            ValidateAttachmentCount(settings, attachments.Count);

            long pendingBytes = 0;
            foreach (var att in attachments)
            {
                ValidateAttachmentSize(settings, att.FileSize);
                pendingBytes += Math.Max(0, att.FileSize);
            }

            await MakeRoomForAttachmentsAsync(
                channelId, attachments.Count, pendingBytes, settings, cancellationToken);
        }

        // For DM channels, check if the other user has blocked the sender
        if (_userBlockService is not null)
        {
            var ch = await _db.Channels.AsNoTracking().FirstOrDefaultAsync(c => c.Id == channelId, cancellationToken);
            if (ch?.Type == Models.ChannelType.DirectMessage)
            {
                var otherMember = await _db.ChannelMembers.AsNoTracking()
                    .FirstOrDefaultAsync(m => m.ChannelId == channelId && m.UserId != caller.UserId, cancellationToken);
                if (otherMember is not null)
                {
                    var isBlocked = await _userBlockService.IsBlockedAsync(caller.UserId, otherMember.UserId, cancellationToken);
                    if (isBlocked)
                        throw new InvalidOperationException("You have been blocked by this user. You cannot send messages.");
                }
            }
        }

        var message = new Message
        {
            ChannelId = channelId,
            SenderUserId = caller.UserId,
            Content = dto.Content,
            Type = dto.ReplyToMessageId.HasValue ? MessageType.Reply : MessageType.Text,
            ReplyToMessageId = dto.ReplyToMessageId
        };

        _db.Messages.Add(message);

        // Create inline attachments if provided
        if (dto.Attachments is { Count: > 0 })
        {
            for (var i = 0; i < dto.Attachments.Count; i++)
            {
                var att = dto.Attachments[i];

                // Defensive sanitization: handle comma+space filename duplication
                var fileName = att.FileName;
                if (fileName is { Length: > 0 })
                {
                    var commaIdx = fileName.IndexOf(", ", StringComparison.Ordinal);
                    if (commaIdx > 0)
                    {
                        var original = fileName;
                        fileName = fileName[..commaIdx];
                        _logger.LogWarning("Sanitized duplicated attachment filename: {Original} -> {Sanitized}", original, fileName);
                    }
                }

                message.Attachments.Add(new MessageAttachment
                {
                    MessageId = message.Id,
                    FileName = fileName,
                    MimeType = att.MimeType,
                    FileSize = att.FileSize,
                    ThumbnailUrl = att.ThumbnailUrl,
                    FileNodeId = att.FileNodeId,
                    SortOrder = i
                });
            }
        }

        // Parse and store mentions
        var mentions = await ParseAndStoreMentionsAsync(message, cancellationToken);

        // Update channel activity
        var channel = await _db.Channels.FindAsync([channelId], cancellationToken);
        if (channel is not null)
        {
            channel.LastActivityAt = DateTime.UtcNow;
        }

        await _db.SaveChangesAsync(cancellationToken);

        // Capture a rich link preview for the first URL in the content (best-effort and
        // SSRF-safe). Runs after the message is persisted so a slow/unreachable page never
        // delays or loses the message itself.
        await TryCaptureLinkPreviewAsync(message, cancellationToken);

        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = caller,
            ModuleId = "dotnetcloud.chat",
            Action = AuditAction.Create,
            EntityType = "Message",
            EntityId = message.Id,
            Description = $"send-message:{channelId}",
        }, cancellationToken);

        await _eventBus.PublishAsync(new MessageSentEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            MessageId = message.Id,
            ChannelId = channelId,
            SenderUserId = caller.UserId,
            Content = message.Content,
            MessageType = message.Type.ToString()
        }, caller, cancellationToken);

        await _eventBus.PublishAsync(new SearchIndexRequestEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            ModuleId = "chat",
            EntityId = message.Id.ToString(),
            Action = SearchIndexAction.Index
        }, caller, cancellationToken);

        // Dispatch mention notifications after the message is persisted
        if (mentions.Count > 0 && _mentionNotifier is not null)
        {
            await _mentionNotifier.DispatchMentionNotificationsAsync(
                message.Id, channelId, caller.UserId, mentions, cancellationToken);
        }

        return await ToMessageDtoAsync(message, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<MessageDto> EditMessageAsync(Guid messageId, EditMessageDto dto, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dto);

        if (string.IsNullOrWhiteSpace(dto.Content))
            throw new ArgumentException("Message content is required.", nameof(dto));

        ValidateMessageContent(await ResolveSettingsAsync(cancellationToken), dto.Content);

        var message = await _db.Messages
            .Include(m => m.Attachments)
            .FirstOrDefaultAsync(m => m.Id == messageId, cancellationToken)
            ?? throw new InvalidOperationException($"Message {messageId} not found.");

        if (message.SenderUserId != caller.UserId)
            throw new UnauthorizedAccessException("Only the message sender can edit a message.");

        message.Content = dto.Content;
        message.EditedAt = DateTime.UtcNow;
        message.IsEdited = true;

        // Re-parse mentions
        var oldMentions = await _db.MessageMentions
            .Where(m => m.MessageId == messageId)
            .ToListAsync(cancellationToken);
        _db.MessageMentions.RemoveRange(oldMentions);
        var newMentions = await ParseAndStoreMentionsAsync(message, cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);

        // Refresh the link preview: the edited content may reference a different URL (or none).
        // Best-effort and SSRF-safe; never fails the edit when the fetch cannot complete.
        await RefreshLinkPreviewAsync(message, cancellationToken);

        await _eventBus.PublishAsync(new MessageEditedEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            MessageId = message.Id,
            ChannelId = message.ChannelId,
            EditedByUserId = caller.UserId,
            NewContent = message.Content
        }, caller, cancellationToken);

        await _eventBus.PublishAsync(new SearchIndexRequestEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            ModuleId = "chat",
            EntityId = message.Id.ToString(),
            Action = SearchIndexAction.Index
        }, caller, cancellationToken);

        // Dispatch mention notifications for new mentions after edit
        if (newMentions.Count > 0 && _mentionNotifier is not null)
        {
            await _mentionNotifier.DispatchMentionNotificationsAsync(
                message.Id, message.ChannelId, caller.UserId, newMentions, cancellationToken);
        }

        return await ToMessageDtoAsync(message, cancellationToken);
    }

    /// <inheritdoc />
    public async Task DeleteMessageAsync(Guid messageId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        var message = await _db.Messages.FindAsync([messageId], cancellationToken)
            ?? throw new InvalidOperationException($"Message {messageId} not found.");

        // Sender or channel admin/owner can delete
        if (message.SenderUserId != caller.UserId)
        {
            var membership = await _db.ChannelMembers
                .AsNoTracking()
                .FirstOrDefaultAsync(m => m.ChannelId == message.ChannelId && m.UserId == caller.UserId, cancellationToken);

            if (membership is null || membership.Role == ChannelMemberRole.Member)
                throw new UnauthorizedAccessException("Only the message sender or a channel admin/owner can delete a message.");
        }

        message.IsDeleted = true;
        message.DeletedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(cancellationToken);

        await _eventBus.PublishAsync(new MessageDeletedEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            MessageId = message.Id,
            ChannelId = message.ChannelId,
            DeletedByUserId = caller.UserId
        }, caller, cancellationToken);

        await _eventBus.PublishAsync(new SearchIndexRequestEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            ModuleId = "chat",
            EntityId = message.Id.ToString(),
            Action = SearchIndexAction.Remove
        }, caller, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<PagedMessageResult> GetMessagesAsync(Guid channelId, int page, int pageSize, CallerContext caller, CancellationToken cancellationToken = default)
    {
        await EnsureCallerCanReadChannelAsync(channelId, caller, cancellationToken);

        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var query = _db.Messages
            .AsNoTracking()
            .Where(m => m.ChannelId == channelId)
            .OrderByDescending(m => m.SentAt);

        var totalCount = await query.CountAsync(cancellationToken);

        var messages = await query
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Include(m => m.Attachments)
            .Include(m => m.Reactions)
            .Include(m => m.Mentions)
            .Include(m => m.LinkPreview)
            // Three collection includes in one query multiply rows (attachments x reactions x
            // mentions). Split them into separate queries.
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        var displayNames = await GetSenderDisplayNamesAsync(messages, cancellationToken);

        var dtos = new List<MessageDto>(messages.Count);
        foreach (var msg in messages)
            dtos.Add(ToMessageDto(msg, displayNames));

        return new PagedMessageResult
        {
            Items = dtos,
            Page = page,
            PageSize = pageSize,
            TotalItems = totalCount
        };
    }

    /// <inheritdoc />
    public async Task<PagedMessageResult> SearchMessagesAsync(Guid channelId, string query, int page, int pageSize, CallerContext caller, CancellationToken cancellationToken = default)
    {
        await EnsureCallerCanReadChannelAsync(channelId, caller, cancellationToken);

        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var dbQuery = _db.Messages
            .AsNoTracking()
            .Where(m => m.ChannelId == channelId && EF.Functions.Like(m.Content, $"%{query}%"))
            .OrderByDescending(m => m.SentAt);

        var totalCount = await dbQuery.CountAsync(cancellationToken);

        var messages = await dbQuery
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Include(m => m.Attachments)
            .Include(m => m.Reactions)
            .Include(m => m.Mentions)
            .Include(m => m.LinkPreview)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        var displayNames = await GetSenderDisplayNamesAsync(messages, cancellationToken);

        var dtos = new List<MessageDto>(messages.Count);
        foreach (var msg in messages)
            dtos.Add(ToMessageDto(msg, displayNames));

        return new PagedMessageResult
        {
            Items = dtos,
            Page = page,
            PageSize = pageSize,
            TotalItems = totalCount
        };
    }

    /// <inheritdoc />
    public async Task<MessageDto?> GetMessageAsync(Guid messageId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        var message = await _db.Messages
            .AsNoTracking()
            .Include(m => m.Attachments)
            .Include(m => m.Reactions)
            .Include(m => m.Mentions)
            .Include(m => m.LinkPreview)
            .FirstOrDefaultAsync(m => m.Id == messageId, cancellationToken);

        if (message is null)
            return null;

        await EnsureCallerCanReadChannelAsync(message.ChannelId, caller, cancellationToken);

        return await ToMessageDtoAsync(message, cancellationToken);
    }

    /// <summary>
    /// Ensures the caller may read messages in the channel. Public channels are readable by any
    /// authenticated caller; every other channel type requires membership. System callers bypass
    /// the check, matching the visibility rule used by <c>ChannelService.GetChannelAsync</c>.
    /// </summary>
    private async Task EnsureCallerCanReadChannelAsync(Guid channelId, CallerContext caller, CancellationToken cancellationToken)
    {
        if (caller.Type == CallerType.System)
            return;

        var channelType = await _db.Channels
            .AsNoTracking()
            .Where(c => c.Id == channelId)
            .Select(c => (ChannelType?)c.Type)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("Channel", channelId);

        if (channelType == ChannelType.Public)
            return;

        var isMember = await _db.ChannelMembers
            .AsNoTracking()
            .AnyAsync(m => m.ChannelId == channelId && m.UserId == caller.UserId, cancellationToken);

        if (!isMember)
        {
            _logger.LogWarning(
                "Denied message read. ChannelId={ChannelId} CallerUserId={CallerUserId}",
                channelId,
                caller.UserId);
            throw new ForbiddenException($"User {caller.UserId} is not a member of channel {channelId}.");
        }
    }

    /// <inheritdoc />
    public async Task<MessageAttachmentDto> AddAttachmentAsync(Guid channelId, Guid messageId, CreateAttachmentDto dto, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dto);

        if (string.IsNullOrWhiteSpace(dto.FileName))
            throw new ArgumentException("File name is required.", nameof(dto));

        if (string.IsNullOrWhiteSpace(dto.MimeType))
            throw new ArgumentException("MIME type is required.", nameof(dto));

        var message = await _db.Messages
            .Include(m => m.Attachments)
            .FirstOrDefaultAsync(m => m.Id == messageId && m.ChannelId == channelId, cancellationToken)
            ?? throw new InvalidOperationException($"Message {messageId} not found in channel {channelId}.");

        if (message.SenderUserId != caller.UserId)
            throw new UnauthorizedAccessException("Only the message sender can add attachments.");

        var settings = await ResolveSettingsAsync(cancellationToken);
        ValidateAttachmentCount(settings, message.Attachments.Count + 1);
        ValidateAttachmentSize(settings, dto.FileSize);
        await MakeRoomForAttachmentsAsync(channelId, 1, Math.Max(0, dto.FileSize), settings, cancellationToken);

        var nextSortOrder = message.Attachments.Count > 0
            ? message.Attachments.Max(a => a.SortOrder) + 1
            : 0;

        // Defensive sanitization: handle comma+space filename duplication
        var fileName = dto.FileName;
        if (fileName is { Length: > 0 })
        {
            var commaIdx = fileName.IndexOf(", ", StringComparison.Ordinal);
            if (commaIdx > 0)
            {
                var original = fileName;
                fileName = fileName[..commaIdx];
                _logger.LogWarning("Sanitized duplicated attachment filename (AddAttachment): {Original} -> {Sanitized}", original, fileName);
            }
        }

        var attachment = new MessageAttachment
        {
            MessageId = messageId,
            FileName = fileName,
            MimeType = dto.MimeType,
            FileSize = dto.FileSize,
            ThumbnailUrl = dto.ThumbnailUrl,
            FileNodeId = dto.FileNodeId,
            SortOrder = nextSortOrder
        };

        _db.MessageAttachments.Add(attachment);
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Attachment {AttachmentId} added to message {MessageId} in channel {ChannelId} by user {UserId}.",
            attachment.Id, messageId, channelId, caller.UserId);

        return new MessageAttachmentDto
        {
            Id = attachment.Id,
            FileName = attachment.FileName,
            MimeType = attachment.MimeType,
            FileSize = attachment.FileSize,
            ThumbnailUrl = attachment.ThumbnailUrl,
            FileNodeId = attachment.FileNodeId
        };
    }

    /// <summary>
    /// Resolves the administrator-configured chat settings, falling back to defaults when no
    /// settings provider is wired (unit tests / standalone hosts).
    /// </summary>
    private async Task<ChatSettings> ResolveSettingsAsync(CancellationToken cancellationToken)
        => _settingsProvider is null
            ? FallbackSettings
            : await _settingsProvider.GetSettingsAsync(cancellationToken);

    /// <summary>Rejects message content longer than the configured maximum.</summary>
    private static void ValidateMessageContent(ChatSettings settings, string content)
    {
        if (content.Length > settings.MaxMessageLength)
        {
            throw new ArgumentException(
                $"Message exceeds the maximum length of {settings.MaxMessageLength} characters.",
                nameof(content));
        }
    }

    /// <summary>Rejects more attachments than the configured maximum for a single message.</summary>
    private static void ValidateAttachmentCount(ChatSettings settings, int attachmentCount)
    {
        if (attachmentCount > settings.MaxAttachmentsPerMessage)
        {
            throw new ArgumentException(
                $"A message can have at most {settings.MaxAttachmentsPerMessage} attachment(s).",
                nameof(attachmentCount));
        }
    }

    /// <summary>Rejects a single attachment larger than the configured maximum.</summary>
    private static void ValidateAttachmentSize(ChatSettings settings, long fileSize)
    {
        if (settings.HasAttachmentSizeLimit && fileSize > settings.MaxAttachmentSizeBytes)
        {
            throw new ArgumentException(
                $"Attachment exceeds the maximum size of {settings.MaxAttachmentSizeMb} MB.",
                nameof(fileSize));
        }
    }

    /// <summary>
    /// Keeps a channel inside its attachment count/storage budget by expiring the oldest messages
    /// that carry attachments, instead of rejecting the write.
    /// </summary>
    /// <remarks>
    /// Mirrors how the per-channel <i>message</i> cap behaves: the channel always stays writable and
    /// its oldest content expires. This needs the retention master switch, because "expire the
    /// oldest" is the retention policy's job — with retention off the attachment ceilings are inert.
    /// In Archive mode the expired messages are written to the archive directory before their rows
    /// are deleted, so a failed export keeps them and the write still succeeds.
    /// </remarks>
    private async Task MakeRoomForAttachmentsAsync(
        Guid channelId, int additionalCount, long additionalBytes, ChatSettings settings, CancellationToken cancellationToken)
    {
        if (_expiryService is null || !settings.RetentionEnabled)
            return;

        if (!settings.HasAttachmentCountLimit && !settings.HasAttachmentStorageLimit)
            return;

        var liveAttachments = _db.MessageAttachments.Where(a =>
            a.Message!.ChannelId == channelId
            && a.Message.ArchivedAt == null
            && !a.Message.IsDeleted);

        long overCount = 0;
        if (settings.HasAttachmentCountLimit)
        {
            var existingCount = await liveAttachments.CountAsync(cancellationToken);
            overCount = Math.Max(0, (long)existingCount + additionalCount - settings.MaxAttachmentsPerChannel);
        }

        long overBytes = 0;
        if (settings.HasAttachmentStorageLimit)
        {
            var existingBytes = await liveAttachments.SumAsync(a => (long?)a.FileSize, cancellationToken) ?? 0;
            overBytes = Math.Max(0, existingBytes + additionalBytes - settings.MaxAttachmentStoragePerChannelBytes);
        }

        if (overCount == 0 && overBytes == 0)
            return;

        var candidates = await _db.Messages
            .Where(m => m.ChannelId == channelId && m.Attachments.Count > 0)
            .OrderBy(m => m.SentAt)
            .Select(m => new
            {
                m.Id,
                Count = m.Attachments.Count,
                Bytes = m.Attachments.Sum(a => (long)a.FileSize)
            })
            .ToListAsync(cancellationToken);

        var toExpire = new List<Guid>();
        foreach (var candidate in candidates)
        {
            if (overCount <= 0 && overBytes <= 0)
                break;

            toExpire.Add(candidate.Id);
            overCount -= candidate.Count;
            overBytes -= candidate.Bytes;
        }

        if (toExpire.Count == 0)
            return;

        var outcome = await _expiryService.ExpireAsync(_db, toExpire, settings, cancellationToken);

        _logger.LogInformation(
            "Channel {ChannelId} attachment budget reached; expired {Expired} of {Candidates} oldest " +
            "message(s) with attachments ({Mode}) to make room.",
            channelId, outcome.RemovedMessageIds.Count, toExpire.Count, settings.RetentionMode);
    }

    /// <summary>
    /// Parses @mentions from message content and stores them in the database.
    /// Supports @all, @channel, and @username mentions.
    /// </summary>
    private async Task<IReadOnlyList<MessageMention>> ParseAndStoreMentionsAsync(
        Message message, CancellationToken cancellationToken)
    {
        var content = message.Content;
        var index = 0;
        var mentions = new List<MessageMention>();

        while (index < content.Length)
        {
            var atIndex = content.IndexOf('@', index);
            if (atIndex < 0)
                break;

            var endIndex = atIndex + 1;
            while (endIndex < content.Length && !char.IsWhiteSpace(content[endIndex]) && content[endIndex] != '@')
                endIndex++;

            var mentionText = content[atIndex..endIndex];
            var length = endIndex - atIndex;

            if (string.Equals(mentionText, "@all", StringComparison.OrdinalIgnoreCase))
            {
                var mention = new MessageMention
                {
                    MessageId = message.Id,
                    Type = MentionType.All,
                    StartIndex = atIndex,
                    Length = length
                };
                _db.MessageMentions.Add(mention);
                mentions.Add(mention);
            }
            else if (string.Equals(mentionText, "@channel", StringComparison.OrdinalIgnoreCase))
            {
                var mention = new MessageMention
                {
                    MessageId = message.Id,
                    Type = MentionType.Channel,
                    StartIndex = atIndex,
                    Length = length
                };
                _db.MessageMentions.Add(mention);
                mentions.Add(mention);
            }
            else if (mentionText.Length > 1 && _userDirectory is not null)
            {
                // Resolve @username against the user directory
                var username = mentionText[1..]; // strip the '@'
                var userId = await _userDirectory.FindUserIdByUsernameAsync(username, cancellationToken);
                if (userId.HasValue)
                {
                    var mention = new MessageMention
                    {
                        MessageId = message.Id,
                        MentionedUserId = userId.Value,
                        Type = MentionType.User,
                        StartIndex = atIndex,
                        Length = length
                    };
                    _db.MessageMentions.Add(mention);
                    mentions.Add(mention);
                }
            }

            index = endIndex;
        }

        return mentions;
    }

    private async Task<MessageDto> ToMessageDtoAsync(Message message, CancellationToken cancellationToken = default)
    {
        IReadOnlyDictionary<Guid, string>? displayNames = null;
        if (_userDirectory is not null)
        {
            displayNames = await _userDirectory.GetDisplayNamesAsync(new[] { message.SenderUserId }, cancellationToken);
        }

        return ToMessageDto(message, displayNames);
    }

    private async Task<IReadOnlyDictionary<Guid, string>?> GetSenderDisplayNamesAsync(
        IReadOnlyCollection<Message> messages,
        CancellationToken cancellationToken)
    {
        if (_userDirectory is null || messages.Count == 0)
        {
            return null;
        }

        // One directory call per page instead of one per message (each call is a gRPC round-trip).
        var senderIds = messages.Select(m => m.SenderUserId).Distinct().ToArray();
        return await _userDirectory.GetDisplayNamesAsync(senderIds, cancellationToken);
    }

    private MessageDto ToMessageDto(Message message, IReadOnlyDictionary<Guid, string>? displayNames)
    {
        var senderName = displayNames?.GetValueOrDefault(message.SenderUserId, string.Empty) ?? string.Empty;

        return new MessageDto
        {
            Id = message.Id,
            ChannelId = message.ChannelId,
            SenderUserId = message.SenderUserId,
            SenderName = senderName,
            Content = message.Content,
            Type = message.Type.ToString(),
            SentAt = message.SentAt,
            EditedAt = message.EditedAt,
            IsEdited = message.IsEdited,
            ReplyToMessageId = message.ReplyToMessageId,
            Attachments = message.Attachments.Select(a => new MessageAttachmentDto
            {
                Id = a.Id,
                FileName = a.FileName,
                MimeType = a.MimeType,
                FileSize = a.FileSize,
                ThumbnailUrl = a.ThumbnailUrl,
                FileNodeId = a.FileNodeId
            }).ToList(),
            Reactions = message.Reactions
                .GroupBy(r => r.Emoji)
                .Select(g => new MessageReactionDto
                {
                    Emoji = g.Key,
                    Count = g.Count(),
                    UserIds = g.Select(r => r.UserId).ToList()
                }).ToList(),
            Mentions = message.Mentions.Select(m => new MessageMentionDto
            {
                Type = m.Type.ToString(),
                MentionedUserId = m.MentionedUserId,
                StartIndex = m.StartIndex,
                Length = m.Length
            }).ToList(),
            LinkPreview = message.LinkPreview is null ? null : new MessageLinkPreviewDto
            {
                Url = message.LinkPreview.Url,
                Title = message.LinkPreview.Title,
                Description = message.LinkPreview.Description,
                ImageUrl = message.LinkPreview.ImageUrl,
                SiteName = message.LinkPreview.SiteName,
                FaviconUrl = message.LinkPreview.FaviconUrl
            }
        };
    }

    /// <summary>
    /// Captures a rich link preview for the first URL in a newly-sent message.
    /// Best-effort: any detection/fetch failure leaves the message without a preview
    /// but never affects message delivery. Assumes the message has no existing preview.
    /// </summary>
    private async Task TryCaptureLinkPreviewAsync(Message message, CancellationToken cancellationToken)
    {
        if (_linkPreviewService is null)
        {
            return;
        }

        var url = _linkPreviewService.FindFirstUrl(message.Content);
        if (url is null)
        {
            return;
        }

        var result = await _linkPreviewService.FetchPreviewAsync(url, cancellationToken);
        if (result is null)
        {
            _logger.LogDebug("Link preview: no metadata captured for {Url}", LogSanitizer.Sanitize(url.ToString()));
            return;
        }

        var preview = new MessageLinkPreview
        {
            MessageId = message.Id,
            Url = result.Url,
            Title = result.Title,
            Description = result.Description,
            ImageUrl = result.ImageUrl,
            SiteName = result.SiteName,
            FaviconUrl = result.FaviconUrl,
            FetchedAt = DateTime.UtcNow
        };

        _db.MessageLinkPreviews.Add(preview);
        message.LinkPreview = preview;
        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogDebug("Link preview captured for message {MessageId} from {Url}", message.Id, LogSanitizer.Sanitize(url.ToString()));
    }

    /// <summary>
    /// Refreshes the link preview after a message edit: removes any previous preview and
    /// captures a fresh one from the (possibly different) first URL in the new content.
    /// Best-effort and SSRF-safe; never fails the edit.
    /// </summary>
    private async Task RefreshLinkPreviewAsync(Message message, CancellationToken cancellationToken)
    {
        var existing = await _db.MessageLinkPreviews
            .FirstOrDefaultAsync(p => p.MessageId == message.Id, cancellationToken);

        if (existing is not null)
        {
            _db.MessageLinkPreviews.Remove(existing);
            await _db.SaveChangesAsync(cancellationToken);
            message.LinkPreview = null;
        }

        await TryCaptureLinkPreviewAsync(message, cancellationToken);
    }
}
