using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Events;
using DotNetCloud.Modules.Chat.DTOs;
using DotNetCloud.Modules.Chat.Events;
using DotNetCloud.Modules.Chat.Models;
using DotNetCloud.Modules.Chat.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using System.Text;
using IUserDirectory = DotNetCloud.Core.Capabilities.IUserDirectory;

namespace DotNetCloud.Modules.Chat.Data.Services;

/// <summary>
/// Manages channel memberships, roles, notification preferences, and unread tracking.
/// </summary>
internal sealed class ChannelMemberService : IChannelMemberService
{
    private const string ChannelNotFoundError = "Channel not found.";

    private readonly ChatDbContext _db;
    private readonly IEventBus _eventBus;
    private readonly IChatRealtimeService? _realtimeService;
    private readonly IUserDirectory? _userDirectory;
    private readonly ILogger<ChannelMemberService> _logger;

    public ChannelMemberService(
        ChatDbContext db,
        IEventBus eventBus,
        ILogger<ChannelMemberService> logger,
        IChatRealtimeService? realtimeService = null,
        IUserDirectory? userDirectory = null)
    {
        _db = db;
        _eventBus = eventBus;
        _realtimeService = realtimeService;
        _userDirectory = userDirectory;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task AddMemberAsync(Guid channelId, Guid userId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        var channel = await _db.Channels
            .FirstOrDefaultAsync(c => c.Id == channelId, cancellationToken)
            ?? throw new InvalidOperationException(ChannelNotFoundError);

        await EnsureCallerCanManageMembersAsync(channelId, caller, cancellationToken);

        var exists = await _db.ChannelMembers
            .AnyAsync(m => m.ChannelId == channelId && m.UserId == userId, cancellationToken);

        if (exists)
            return;

        _db.ChannelMembers.Add(new ChannelMember
        {
            ChannelId = channelId,
            UserId = userId,
            Role = ChannelMemberRole.Member
        });

        // DM → Group auto-conversion: when a 3rd member is added to a DirectMessage channel,
        // automatically escalate to a Group channel so all members see prior messages.
        if (channel.Type == ChannelType.DirectMessage)
        {
            var currentMemberCount = await _db.ChannelMembers
                .CountAsync(m => m.ChannelId == channelId, cancellationToken);

            // currentMemberCount doesn't include the new member yet (not saved),
            // so if there are already 2 members, adding a 3rd triggers conversion.
            if (currentMemberCount >= 2)
            {
                channel.Type = ChannelType.Group;
                _logger.LogInformation(
                    "Channel {ChannelId} auto-converted from DirectMessage to Group (3rd member {UserId} added by {AddedBy})",
                    channelId, userId, caller.UserId);
            }
        }

        await _db.SaveChangesAsync(cancellationToken);

        if (_realtimeService is not null)
        {
            await _realtimeService.AddUserToChannelGroupAsync(userId, channelId, cancellationToken);
        }

        await _eventBus.PublishAsync(new UserJoinedChannelEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            ChannelId = channelId,
            UserId = userId,
            AddedByUserId = caller.UserId
        }, caller, cancellationToken);

        _logger.LogInformation("User {UserId} added to channel {ChannelId} by {AddedBy}", userId, channelId, caller.UserId);
    }

    /// <inheritdoc />
    public async Task RemoveMemberAsync(Guid channelId, Guid userId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        var channel = await _db.Channels
            .FirstOrDefaultAsync(c => c.Id == channelId, cancellationToken)
            ?? throw new InvalidOperationException(ChannelNotFoundError);

        var membership = await _db.ChannelMembers
            .FirstOrDefaultAsync(m => m.ChannelId == channelId && m.UserId == userId, cancellationToken);

        if (membership is null)
            return;

        if (!IsSystemCaller(caller) && caller.UserId != userId)
        {
            await EnsureCallerCanManageMembersAsync(channelId, caller, cancellationToken);
        }

        if (membership.Role == ChannelMemberRole.Owner)
        {
            var ownerCount = await _db.ChannelMembers
                .CountAsync(m => m.ChannelId == channelId && m.Role == ChannelMemberRole.Owner, cancellationToken);

            if (ownerCount <= 1)
            {
                throw new InvalidOperationException("Cannot remove the last owner from the channel.");
            }
        }

        // When a user leaves a 1:1 DM the conversation is over for both parties — delete it.
        if (channel.Type == ChannelType.DirectMessage)
        {
            var allMemberIds = await _db.ChannelMembers
                .Where(m => m.ChannelId == channelId)
                .Select(m => m.UserId)
                .ToListAsync(cancellationToken);

            channel.IsDeleted = true;
            channel.DeletedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(cancellationToken);

            if (_realtimeService is not null)
            {
                foreach (var memberId in allMemberIds)
                {
                    await _realtimeService.RemoveUserFromChannelGroupAsync(memberId, channelId, cancellationToken);
                }
            }

            await _eventBus.PublishAsync(new ChannelDeletedEvent
            {
                EventId = Guid.CreateVersion7(),
                CreatedAt = DateTime.UtcNow,
                ChannelId = channelId,
                ChannelName = channel.Name,
                DeletedByUserId = userId
            }, caller, cancellationToken);

            _logger.LogInformation("DM channel {ChannelId} deleted because user {UserId} left", channelId, userId);
            return;
        }

        _db.ChannelMembers.Remove(membership);
        await _db.SaveChangesAsync(cancellationToken);

        if (_realtimeService is not null)
        {
            await _realtimeService.RemoveUserFromChannelGroupAsync(userId, channelId, cancellationToken);
        }

        await _eventBus.PublishAsync(new UserLeftChannelEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            ChannelId = channelId,
            UserId = userId,
            RemovedByUserId = caller.UserId
        }, caller, cancellationToken);

        _logger.LogInformation("User {UserId} removed from channel {ChannelId} by {RemovedBy}", userId, channelId, caller.UserId);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ChannelMemberDto>> ListMembersAsync(Guid channelId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        await EnsureChannelExistsAsync(channelId, cancellationToken);
        await EnsureCallerCanAccessChannelAsync(channelId, caller, cancellationToken);

        var members = await _db.ChannelMembers
            .AsNoTracking()
            .Where(m => m.ChannelId == channelId)
            .OrderBy(m => m.JoinedAt)
            .ToListAsync(cancellationToken);

        var userIds = members.Select(m => m.UserId).Distinct();
        var displayNames = _userDirectory is not null
            ? await _userDirectory.GetDisplayNamesAsync(userIds, cancellationToken)
            : new Dictionary<Guid, string>();

        return members.Select(m => new ChannelMemberDto
        {
            UserId = m.UserId,
            DisplayName = displayNames.GetValueOrDefault(m.UserId, m.UserId.ToString()[..8]),
            Role = m.Role.ToString(),
            JoinedAt = m.JoinedAt,
            IsMuted = m.IsMuted,
            NotificationPref = m.NotificationPref.ToString()
        }).ToList();
    }

    /// <inheritdoc />
    public async Task UpdateMemberRoleAsync(Guid channelId, Guid userId, ChannelMemberRole role, CallerContext caller, CancellationToken cancellationToken = default)
    {
        await EnsureChannelExistsAsync(channelId, cancellationToken);
        await EnsureCallerCanManageMembersAsync(channelId, caller, cancellationToken);

        var membership = await _db.ChannelMembers
            .FirstOrDefaultAsync(m => m.ChannelId == channelId && m.UserId == userId, cancellationToken)
            ?? throw new InvalidOperationException($"User {userId} is not a member of channel {channelId}.");

        if (membership.Role == ChannelMemberRole.Owner && role != ChannelMemberRole.Owner)
        {
            var ownerCount = await _db.ChannelMembers
                .CountAsync(m => m.ChannelId == channelId && m.Role == ChannelMemberRole.Owner, cancellationToken);

            if (ownerCount <= 1)
            {
                throw new InvalidOperationException("Cannot demote the last owner of the channel.");
            }
        }

        membership.Role = role;
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("User {UserId} role updated to {Role} in channel {ChannelId}", userId, role, channelId);
    }

    /// <inheritdoc />
    public async Task UpdateNotificationPreferenceAsync(Guid channelId, NotificationPreference pref, CallerContext caller, CancellationToken cancellationToken = default)
    {
        await EnsureChannelExistsAsync(channelId, cancellationToken);

        var membership = await _db.ChannelMembers
            .FirstOrDefaultAsync(m => m.ChannelId == channelId && m.UserId == caller.UserId, cancellationToken)
            ?? throw new InvalidOperationException($"User {caller.UserId} is not a member of channel {channelId}.");

        membership.NotificationPref = pref;
        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task SetMuteAsync(Guid channelId, bool muted, CallerContext caller, CancellationToken cancellationToken = default)
    {
        await EnsureChannelExistsAsync(channelId, cancellationToken);

        var membership = await _db.ChannelMembers
            .FirstOrDefaultAsync(m => m.ChannelId == channelId && m.UserId == caller.UserId, cancellationToken)
            ?? throw new InvalidOperationException($"User {caller.UserId} is not a member of channel {channelId}.");

        membership.IsMuted = muted;
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("User {UserId} {Action} channel {ChannelId}",
            caller.UserId, muted ? "muted" : "unmuted", channelId);
    }

    /// <inheritdoc />
    public async Task MarkAsReadAsync(Guid channelId, Guid messageId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        await EnsureChannelExistsAsync(channelId, cancellationToken);

        var membership = await _db.ChannelMembers
            .FirstOrDefaultAsync(m => m.ChannelId == channelId && m.UserId == caller.UserId, cancellationToken)
            ?? throw new InvalidOperationException($"User {caller.UserId} is not a member of channel {channelId}.");

        var messageExists = await _db.Messages
            .AsNoTracking()
            .AnyAsync(m => m.Id == messageId && m.ChannelId == channelId, cancellationToken);

        if (!messageExists)
            throw new InvalidOperationException($"Message {messageId} not found in channel {channelId}.");

        membership.LastReadAt = DateTime.UtcNow;
        membership.LastReadMessageId = messageId;
        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<UnreadCountDto>> GetUnreadCountsAsync(CallerContext caller, CancellationToken cancellationToken = default)
    {
        var memberships = await _db.ChannelMembers
            .AsNoTracking()
            .Where(m => m.UserId == caller.UserId)
            .Select(m => new { m.ChannelId, m.IsMuted, m.IsPinned, m.LastReadAt })
            .ToListAsync(cancellationToken);

        if (memberships.Count == 0)
        {
            return [];
        }

        // One grouped query for unread and one for mentions. The previous loop ran two COUNT
        // queries per channel, so a user in 200 channels issued 400 round trips per badge load.
        var unreadCounts = await (
            from membership in _db.ChannelMembers.AsNoTracking()
            where membership.UserId == caller.UserId
            join message in _db.Messages.AsNoTracking() on membership.ChannelId equals message.ChannelId
            where membership.LastReadAt == null || message.SentAt > membership.LastReadAt
            group message.Id by message.ChannelId into grouped
            select new { ChannelId = grouped.Key, Count = grouped.Count() })
            .ToDictionaryAsync(x => x.ChannelId, x => x.Count, cancellationToken);

        var mentionCounts = await (
            from membership in _db.ChannelMembers.AsNoTracking()
            where membership.UserId == caller.UserId
            join message in _db.Messages.AsNoTracking() on membership.ChannelId equals message.ChannelId
            join mention in _db.MessageMentions.AsNoTracking() on message.Id equals mention.MessageId
            where mention.MentionedUserId == caller.UserId
                || mention.Type == MentionType.All
                || mention.Type == MentionType.Channel
            where membership.LastReadAt == null || message.SentAt > membership.LastReadAt
            group message.Id by message.ChannelId into grouped
            select new { ChannelId = grouped.Key, Count = grouped.Count() })
            .ToDictionaryAsync(x => x.ChannelId, x => x.Count, cancellationToken);

        return memberships
            .Select(membership => new UnreadCountDto
            {
                ChannelId = membership.ChannelId,
                UnreadCount = unreadCounts.GetValueOrDefault(membership.ChannelId),
                MentionCount = mentionCounts.GetValueOrDefault(membership.ChannelId),
                IsMuted = membership.IsMuted,
                IsPinned = membership.IsPinned,
            })
            .ToList();
    }

    /// <inheritdoc />
    public async Task<ChatAlertsCheckResult> GetAlertsAsync(
        CallerContext caller,
        string? knownToken = null,
        CancellationToken cancellationToken = default)
    {
        // This is the mobile poll path (every 30-60 s per device). Everything below is a CONSTANT number
        // of queries: the existing GetUnreadCountsAsync runs 2 queries per channel membership, which is
        // fine for an interactive call and not fine here.
        var memberships = await _db.ChannelMembers
            .AsNoTracking()
            .Where(m => m.UserId == caller.UserId)
            .Select(m => new { m.ChannelId, m.IsMuted, m.LastReadAt })
            .ToListAsync(cancellationToken);

        if (memberships.Count == 0)
        {
            // Deterministic empty state, so a user with no channels still gets a stable token — and can
            // still be answered 304 when nothing has changed.
            var emptyToken = BuildAlertsToken("no-memberships");

            if (!string.IsNullOrEmpty(knownToken) && string.Equals(knownToken, emptyToken, StringComparison.Ordinal))
                return new ChatAlertsCheckResult { ETag = emptyToken, NotModified = true };

            return new ChatAlertsCheckResult { ETag = emptyToken, Alerts = new ChatAlertsDto() };
        }

        var channelIds = memberships.Select(m => m.ChannelId).ToList();

        // Change detection. A new or removed message always moves the count and/or the maximum SentAt,
        // so a matching token guarantees the aggregate below would be identical — which is what lets an
        // idle poll stop here instead of computing it.
        var messageTotal = await _db.Messages
            .AsNoTracking()
            .CountAsync(msg => channelIds.Contains(msg.ChannelId), cancellationToken);

        var changedAt = await _db.Messages
            .AsNoTracking()
            .Where(msg => channelIds.Contains(msg.ChannelId))
            .MaxAsync(msg => (DateTime?)msg.SentAt, cancellationToken);

        // Read state and mute state both feed the aggregate, so they belong in the token too.
        var roster = string.Join(';', memberships
            .OrderBy(m => m.ChannelId)
            .Select(m => $"{m.ChannelId:N}:{(m.IsMuted ? 1 : 0)}:{m.LastReadAt?.Ticks ?? 0}"));

        var token = BuildAlertsToken($"{roster}|{messageTotal}|{changedAt?.Ticks ?? 0}");

        if (!string.IsNullOrEmpty(knownToken) && string.Equals(knownToken, token, StringComparison.Ordinal))
            return new ChatAlertsCheckResult { ETag = token, NotModified = true };

        // Per-channel unread counts, grouped — one query regardless of the membership count.
        var unreadRows = await _db.Messages
            .AsNoTracking()
            .Where(msg => channelIds.Contains(msg.ChannelId))
            .Join(
                _db.ChannelMembers.AsNoTracking().Where(m => m.UserId == caller.UserId),
                msg => msg.ChannelId,
                member => member.ChannelId,
                (msg, member) => new { msg.ChannelId, msg.SentAt, member.LastReadAt })
            .Where(row => row.LastReadAt == null || row.SentAt > row.LastReadAt)
            .GroupBy(row => row.ChannelId)
            .Select(g => new { ChannelId = g.Key, Unread = g.Count(), LastUnreadAt = g.Max(x => x.SentAt) })
            .ToListAsync(cancellationToken);

        // Unread mentions, mirroring the predicate used by GetUnreadCountsAsync (mention rows are counted,
        // not distinct messages) so the two summaries can never disagree.
        var mentionRows = await _db.MessageMentions
            .AsNoTracking()
            .Join(_db.Messages.AsNoTracking(), mention => mention.MessageId, msg => msg.Id,
                (mention, msg) => new { mention, msg })
            .Where(x => channelIds.Contains(x.msg.ChannelId)
                     && (x.mention.MentionedUserId == caller.UserId
                         || x.mention.Type == MentionType.All
                         || x.mention.Type == MentionType.Channel))
            .Join(
                _db.ChannelMembers.AsNoTracking().Where(m => m.UserId == caller.UserId),
                x => x.msg.ChannelId,
                member => member.ChannelId,
                (x, member) => new { x.msg.ChannelId, x.msg.SentAt, member.LastReadAt })
            .Where(row => row.LastReadAt == null || row.SentAt > row.LastReadAt)
            .GroupBy(row => row.ChannelId)
            .Select(g => new { ChannelId = g.Key, Mentions = g.Count() })
            .ToListAsync(cancellationToken);

        var unreadByChannel = unreadRows.ToDictionary(row => row.ChannelId);
        var mentionsByChannel = mentionRows.ToDictionary(row => row.ChannelId, row => row.Mentions);

        var unreadTotal = 0;
        var mentionTotal = 0;
        var unmutedUnread = 0;
        var unmutedMentions = 0;
        Guid? topChannelId = null;
        var topUnreadAt = DateTime.MinValue;

        foreach (var membership in memberships)
        {
            unreadByChannel.TryGetValue(membership.ChannelId, out var row);
            var unread = row?.Unread ?? 0;
            var mentions = mentionsByChannel.GetValueOrDefault(membership.ChannelId);

            unreadTotal += unread;
            mentionTotal += mentions;

            if (membership.IsMuted)
                continue;

            unmutedUnread += unread;
            unmutedMentions += mentions;

            // Tap target: the UNMUTED channel with the most recent unread message, so a notification
            // never deep-links into a channel that was deliberately silenced.
            if (unread > 0 && row is not null && row.LastUnreadAt > topUnreadAt)
            {
                topUnreadAt = row.LastUnreadAt;
                topChannelId = membership.ChannelId;
            }
        }

        return new ChatAlertsCheckResult
        {
            ETag = token,
            Alerts = new ChatAlertsDto
            {
                Unread = unreadTotal,
                Mentions = mentionTotal,
                UnmutedUnread = unmutedUnread,
                UnmutedMentions = unmutedMentions,
                TopChannelId = topChannelId,
                ChangedAt = changedAt
            }
        };
    }

    /// <summary>
    /// Builds a deterministic entity-tag from the supplied canonical state string.
    /// </summary>
    /// <remarks>
    /// ⚠️ <c>string.GetHashCode()</c> must never be used here: .NET randomizes string hashing per process,
    /// so the token would change on every module-host restart and clients would lose conditional polling.
    /// SHA-256 of a canonical string is stable across restarts and machines.
    /// </remarks>
    private static string BuildAlertsToken(string canonical)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return $"\"{Convert.ToHexString(hash)[..32]}\"";
    }

    private async Task EnsureChannelExistsAsync(Guid channelId, CancellationToken cancellationToken)
    {
        var exists = await _db.Channels
            .AsNoTracking()
            .AnyAsync(c => c.Id == channelId, cancellationToken);

        if (!exists)
            throw new InvalidOperationException(ChannelNotFoundError);
    }

    /// <inheritdoc />
    public async Task<bool> IsMemberAsync(Guid channelId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        return await _db.ChannelMembers
            .AsNoTracking()
            .AnyAsync(m => m.ChannelId == channelId && m.UserId == caller.UserId, cancellationToken);
    }

    /// <inheritdoc />
    public async Task SetDmAcceptedAsync(Guid channelId, bool accepted, CallerContext caller, CancellationToken cancellationToken = default)
    {
        var membership = await _db.ChannelMembers
            .FirstOrDefaultAsync(m => m.ChannelId == channelId && m.UserId == caller.UserId, cancellationToken)
            ?? throw new InvalidOperationException($"User {caller.UserId} is not a member of channel {channelId}.");

        membership.IsDmAccepted = accepted;
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "DM acceptance set to {Accepted} for user {UserId} in channel {ChannelId}",
            accepted, caller.UserId, channelId);
    }

    private async Task EnsureCallerCanAccessChannelAsync(Guid channelId, CallerContext caller, CancellationToken cancellationToken)
    {
        if (IsSystemCaller(caller))
            return;

        var isMember = await _db.ChannelMembers
            .AsNoTracking()
            .AnyAsync(m => m.ChannelId == channelId && m.UserId == caller.UserId, cancellationToken);

        if (!isMember)
        {
            _logger.LogWarning(
                "Denied channel access. ChannelId={ChannelId} CallerUserId={CallerUserId}",
                channelId,
                caller.UserId);
            throw new UnauthorizedAccessException($"User {caller.UserId} is not a member of channel {channelId}.");
        }
    }

    private async Task EnsureCallerCanManageMembersAsync(Guid channelId, CallerContext caller, CancellationToken cancellationToken)
    {
        if (IsSystemCaller(caller))
            return;

        var membership = await _db.ChannelMembers
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.ChannelId == channelId && m.UserId == caller.UserId, cancellationToken);

        if (membership is null || (membership.Role != ChannelMemberRole.Owner && membership.Role != ChannelMemberRole.Admin))
        {
            _logger.LogWarning(
                "Denied member-management action. ChannelId={ChannelId} CallerUserId={CallerUserId} CallerRole={CallerRole}",
                channelId,
                caller.UserId,
                membership?.Role);
            throw new UnauthorizedAccessException($"User {caller.UserId} is not an owner or admin of channel {channelId}.");
        }
    }

    private static bool IsSystemCaller(CallerContext caller)
        => caller.Type == CallerType.System;
}
