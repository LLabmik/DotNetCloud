using Api = DotNetCloud.Core.Grpc.ModuleApi.V1;

namespace DotNetCloud.Core.Server.Rest;

/// <summary>
/// Request bodies accepted by the internal module REST facade.
/// </summary>
/// <remarks>
/// These are the JSON counterparts of the canonical <c>module_api.proto</c> requests. None of them
/// carries a caller or module identity: identity always comes from the transport headers, exactly
/// as on the gRPC surface.
/// </remarks>
internal static class ModuleRestContracts
{
    /// <summary>Body of <c>POST /notifications</c>.</summary>
    /// <param name="Title">Notification title (bounded by <c>ModuleNotificationLimits</c>).</param>
    /// <param name="Body">Optional notification body.</param>
    /// <param name="Category">Optional category (for example <c>Reminder</c>).</param>
    /// <param name="Link">Optional site-relative action link.</param>
    /// <param name="RecipientUserIds">Recipient user ids.</param>
    public sealed record NotificationRequest(
        string? Title,
        string? Body,
        string? Category,
        string? Link,
        IReadOnlyList<string>? RecipientUserIds)
    {
        /// <summary>Maps the request onto the canonical message.</summary>
        /// <returns>The canonical request.</returns>
        public Api.SendNotificationRequest ToProto()
        {
            var request = new Api.SendNotificationRequest
            {
                Title = Title ?? string.Empty,
                Body = Body ?? string.Empty,
                Category = Category ?? string.Empty,
                Link = Link ?? string.Empty,
            };

            if (RecipientUserIds is not null)
            {
                request.RecipientUserIds.AddRange(RecipientUserIds);
            }

            return request;
        }
    }

    /// <summary>Body of <c>POST /admin/operations</c>.</summary>
    /// <param name="Operation">The allowlisted operation name.</param>
    /// <param name="ModuleId">Optional target module id.</param>
    /// <param name="Lines">Optional log line count.</param>
    /// <param name="Level">Optional log level filter.</param>
    /// <param name="ConversationId">Optional conversation id for audit correlation.</param>
    /// <param name="Component">Optional component name for component.status / component.restart.</param>
    public sealed record AdminOperationRequest(
        string? Operation,
        string? ModuleId,
        int? Lines,
        string? Level,
        string? ConversationId,
        string? Component = null)
    {
        /// <summary>Maps the request onto the canonical message.</summary>
        /// <returns>The canonical request.</returns>
        public Api.ExecuteAdminOperationRequest ToProto() => new()
        {
            Operation = Operation ?? string.Empty,
            TargetModuleId = ModuleId ?? string.Empty,
            Lines = Lines ?? 0,
            Level = Level ?? string.Empty,
            ConversationId = ConversationId ?? string.Empty,
            Component = Component ?? string.Empty,
        };
    }

    /// <summary>Body of <c>POST /events</c>.</summary>
    /// <param name="EventType">The platform event type name.</param>
    /// <param name="PayloadJson">The event payload as JSON.</param>
    public sealed record EventRequest(string? EventType, string? PayloadJson)
    {
        /// <summary>Maps the request onto the canonical message.</summary>
        /// <returns>The canonical request.</returns>
        public Api.PublishEventRequest ToProto() => new()
        {
            EventType = EventType ?? string.Empty,
            PayloadJson = PayloadJson ?? string.Empty,
        };
    }

    /// <summary>Body of <c>POST /search/index</c>.</summary>
    /// <param name="EntityId">The entity being indexed.</param>
    /// <param name="Action">0 = index/upsert, 1 = remove.</param>
    public sealed record SearchIndexRequest(string? EntityId, int Action)
    {
        /// <summary>Maps the request onto the canonical message.</summary>
        /// <returns>The canonical request.</returns>
        public Api.SubmitSearchIndexRequest ToProto() => new()
        {
            EntityId = EntityId ?? string.Empty,
            Action = Action,
        };
    }

    /// <summary>Body of <c>POST /realtime/broadcast</c>.</summary>
    /// <param name="Group">The real-time group to target.</param>
    /// <param name="EventName">The SignalR event name.</param>
    /// <param name="PayloadJson">The payload as JSON.</param>
    /// <param name="TargetUserId">Optional single-user target.</param>
    public sealed record RealtimeBroadcastRequest(
        string? Group,
        string? EventName,
        string? PayloadJson,
        string? TargetUserId)
    {
        /// <summary>Maps the request onto the canonical message.</summary>
        /// <returns>The canonical request.</returns>
        public Api.BroadcastRealtimeEventRequest ToProto() => new()
        {
            Group = Group ?? string.Empty,
            EventName = EventName ?? string.Empty,
            PayloadJson = PayloadJson ?? string.Empty,
            TargetUserId = TargetUserId ?? string.Empty,
        };
    }

    /// <summary>Body of <c>POST /audit</c>.</summary>
    /// <param name="Action">The numeric <c>AuditAction</c> value.</param>
    /// <param name="EntityType">The entity type.</param>
    /// <param name="EntityId">The entity id.</param>
    /// <param name="Description">Optional description.</param>
    public sealed record AuditRequest(int Action, string? EntityType, string? EntityId, string? Description)
    {
        /// <summary>Maps the request onto the canonical message.</summary>
        /// <returns>The canonical request.</returns>
        public Api.LogAuditRequest ToProto() => new()
        {
            Action = Action,
            EntityType = EntityType ?? string.Empty,
            EntityId = EntityId ?? string.Empty,
            Description = Description ?? string.Empty,
        };
    }

    /// <summary>Body of <c>PUT /settings/{key}</c>.</summary>
    /// <param name="Value">The value to store.</param>
    public sealed record SettingRequest(string? Value)
    {
        /// <summary>Maps the request onto the canonical message.</summary>
        /// <returns>The canonical request.</returns>
        public Api.SetSettingRequest ToProto() => new() { Value = Value ?? string.Empty };
    }

    /// <summary>Body of <c>POST /files/module-files</c>.</summary>
    /// <param name="ParentId">Target folder; empty/null = root.</param>
    /// <param name="FileName">Display name.</param>
    /// <param name="MimeType">MIME type.</param>
    /// <param name="ExternalId">The module's stable record id.</param>
    public sealed record CreateModuleFileRequest(
        string? ParentId,
        string? FileName,
        string? MimeType,
        string? ExternalId);

    /// <summary>Body of <c>PATCH /files/module-files/{nodeId}</c>.</summary>
    /// <param name="FileName">New display name, or null to keep.</param>
    /// <param name="MimeType">New MIME type, or null to keep.</param>
    /// <param name="ExternalId">New external id, or null to keep.</param>
    public sealed record UpdateModuleFileRequest(
        string? FileName,
        string? MimeType,
        string? ExternalId);

    /// <summary>Body of <c>POST /files/module-files/{nodeId}/shares</c>.</summary>
    /// <param name="ShareType">Target kind: <c>User</c>, <c>Team</c> or <c>Group</c>.</param>
    /// <param name="SharedWithId">Target user, team or group id.</param>
    /// <param name="Permission"><c>Read</c>, <c>ReadWrite</c> or <c>Full</c>.</param>
    /// <param name="ExpiresAt">Optional RFC 3339 expiry.</param>
    public sealed record CreateModuleFileShareRequest(
        string? ShareType,
        string? SharedWithId,
        string? Permission,
        string? ExpiresAt);

    /// <summary>Body of <c>POST /anonymous-shares</c>.</summary>
    /// <param name="ResourceId">The module resource id to share.</param>
    /// <param name="ExpiresAt">Optional RFC 3339 expiry.</param>
    public sealed record CreateAnonymousShareRequest(string? ResourceId, string? ExpiresAt);

    /// <summary>Body of <c>PUT /media-library/sources</c> and the two not-in-sources queries.</summary>
    /// <param name="Sources">The full source list.</param>
    public sealed record MediaSourcesRequest(IReadOnlyList<MediaSourceRequest>? Sources)
    {
        /// <summary>Maps the request onto a canonical source list.</summary>
        /// <returns>The sources.</returns>
        public IReadOnlyList<Api.ModuleMediaLibrarySource> ToProto() =>
            (Sources ?? [])
                .Select(source => new Api.ModuleMediaLibrarySource
                {
                    SourceKind = source.SourceKind ?? string.Empty,
                    FolderId = source.FolderId ?? string.Empty,
                    SharedFolderId = source.SharedFolderId ?? string.Empty,
                    RelativePath = source.RelativePath ?? string.Empty,
                    DisplayPath = source.DisplayPath ?? string.Empty,
                    DisplayName = source.DisplayName ?? string.Empty,
                    Enabled = source.Enabled,
                })
                .ToArray();
    }

    /// <summary>One source inside <see cref="MediaSourcesRequest"/>.</summary>
    /// <param name="SourceKind"><c>OwnedFileNode</c> or <c>SharedMount</c>.</param>
    /// <param name="FolderId">Owned folder id; empty for the user's root or a shared mount.</param>
    /// <param name="SharedFolderId">Admin shared-folder id for a shared mount.</param>
    /// <param name="RelativePath">Path inside an admin shared folder; empty at its root.</param>
    /// <param name="DisplayPath">User-facing path.</param>
    /// <param name="DisplayName">User-facing name.</param>
    /// <param name="Enabled">Whether the source participates in scans.</param>
    public sealed record MediaSourceRequest(
        string? SourceKind,
        string? FolderId,
        string? SharedFolderId,
        string? RelativePath,
        string? DisplayPath,
        string? DisplayName,
        bool Enabled);
}
