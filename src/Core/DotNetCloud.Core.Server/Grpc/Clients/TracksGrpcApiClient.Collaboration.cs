using System.Security.Claims;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Modules.Tracks.Host.Protos;
using DotNetCloud.Core.Services.ModuleApis;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DotNetCloud.Core.Server.Grpc.Clients;

public sealed partial class TracksGrpcApiClient
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<WorkItemCommentDto>> ListCommentsAsync(Guid workItemId, int skip = 0, int take = 50, CancellationToken ct = default)
    {
        var request = new ListCommentsRequest
        {
            WorkItemId = workItemId.ToString(),
            UserId = GetUserId(),
            Skip = skip,
            Take = take
        };
        try
        {
            var response = await _client.Value.ListCommentsAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Comments.Select(ToCommentDto).Where(c => c is not null).Select(c => c!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListCommentsAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<WorkItemCommentDto?> CreateCommentAsync(Guid workItemId, string content, CancellationToken ct = default)
    {
        var request = new CreateCommentRequest
        {
            WorkItemId = workItemId.ToString(),
            UserId = GetUserId(),
            Content = content ?? string.Empty
        };
        try
        {
            var response = await _client.Value.CreateCommentAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToCommentDto(response.Comment) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.CreateCommentAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<WorkItemCommentDto?> UpdateCommentAsync(Guid workItemId, Guid commentId, string content, CancellationToken ct = default)
    {
        var request = new UpdateCommentRequest
        {
            WorkItemId = workItemId.ToString(),
            CommentId = commentId.ToString(),
            UserId = GetUserId(),
            Content = content ?? string.Empty
        };
        try
        {
            var response = await _client.Value.UpdateCommentAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToCommentDto(response.Comment) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.UpdateCommentAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task DeleteCommentAsync(Guid workItemId, Guid commentId, CancellationToken ct = default)
    {
        var request = new DeleteCommentRequest
        {
            WorkItemId = workItemId.ToString(),
            CommentId = commentId.ToString(),
            UserId = GetUserId()
        };
        try
        {
            await _client.Value.DeleteCommentAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.DeleteCommentAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<WorkItemCommentDto>> ListDeletedCommentsAsync(Guid workItemId, CancellationToken ct = default)
    {
        var request = new ListDeletedCommentsRequest { WorkItemId = workItemId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.ListDeletedCommentsAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Comments.Select(ToCommentDto).Where(c => c is not null).Select(c => c!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListDeletedCommentsAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task RestoreCommentAsync(Guid workItemId, Guid commentId, CancellationToken ct = default)
    {
        var request = new RestoreCommentRequest
        {
            WorkItemId = workItemId.ToString(),
            CommentId = commentId.ToString(),
            UserId = GetUserId()
        };
        try
        {
            await _client.Value.RestoreCommentAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.RestoreCommentAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task PermanentDeleteCommentAsync(Guid workItemId, Guid commentId, CancellationToken ct = default)
    {
        var request = new PermanentDeleteCommentRequest
        {
            WorkItemId = workItemId.ToString(),
            CommentId = commentId.ToString(),
            UserId = GetUserId()
        };
        try
        {
            await _client.Value.PermanentDeleteCommentAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.PermanentDeleteCommentAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Checklists ────────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<IReadOnlyList<ChecklistDto>> ListChecklistsAsync(Guid itemId, CancellationToken ct = default)
    {
        var request = new ListChecklistsRequest { ItemId = itemId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.ListChecklistsAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Checklists.Select(ToChecklistDto).Where(c => c is not null).Select(c => c!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListChecklistsAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<ChecklistDto?> CreateChecklistAsync(Guid itemId, string title, CancellationToken ct = default)
    {
        var request = new CreateChecklistRequest
        {
            ItemId = itemId.ToString(),
            UserId = GetUserId(),
            Title = title ?? string.Empty
        };
        try
        {
            var response = await _client.Value.CreateChecklistAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToChecklistDto(response.Checklist) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.CreateChecklistAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task DeleteChecklistAsync(Guid itemId, Guid checklistId, CancellationToken ct = default)
    {
        var request = new DeleteChecklistRequest
        {
            ItemId = itemId.ToString(),
            ChecklistId = checklistId.ToString(),
            UserId = GetUserId()
        };
        try
        {
            await _client.Value.DeleteChecklistAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.DeleteChecklistAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<ChecklistItemDto?> AddChecklistItemAsync(Guid itemId, Guid checklistId, string title, CancellationToken ct = default)
    {
        var request = new AddChecklistItemRequest
        {
            ItemId = itemId.ToString(),
            ChecklistId = checklistId.ToString(),
            UserId = GetUserId(),
            Title = title ?? string.Empty
        };
        try
        {
            var response = await _client.Value.AddChecklistItemAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToChecklistItemDto(response.ChecklistItem) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.AddChecklistItemAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<ChecklistItemDto?> ToggleChecklistItemAsync(Guid itemId, Guid checklistId, Guid checklistItemId, CancellationToken ct = default)
    {
        var request = new ToggleChecklistItemRequest
        {
            ItemId = itemId.ToString(),
            ChecklistId = checklistId.ToString(),
            ChecklistItemId = checklistItemId.ToString(),
            UserId = GetUserId()
        };
        try
        {
            var response = await _client.Value.ToggleChecklistItemAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToChecklistItemDto(response.ChecklistItem) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ToggleChecklistItemAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task DeleteChecklistItemAsync(Guid itemId, Guid checklistId, Guid checklistItemId, CancellationToken ct = default)
    {
        var request = new DeleteChecklistItemRequest
        {
            ItemId = itemId.ToString(),
            ChecklistId = checklistId.ToString(),
            ChecklistItemId = checklistItemId.ToString(),
            UserId = GetUserId()
        };
        try
        {
            await _client.Value.DeleteChecklistItemAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.DeleteChecklistItemAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Attachments ────────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<IReadOnlyList<WorkItemAttachmentDto>> ListAttachmentsAsync(Guid workItemId, CancellationToken ct = default)
    {
        var request = new ListAttachmentsRequest { WorkItemId = workItemId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.ListAttachmentsAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Attachments.Select(ToAttachmentDto).Where(a => a is not null).Select(a => a!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListAttachmentsAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<WorkItemAttachmentDto?> AddAttachmentAsync(Guid workItemId, string fileName, string? url, Guid? fileNodeId, CancellationToken ct = default)
    {
        var request = new AddAttachmentRequest
        {
            WorkItemId = workItemId.ToString(),
            UserId = GetUserId(),
            FileName = fileName ?? string.Empty,
            Url = url ?? string.Empty,
            FileNodeId = fileNodeId?.ToString() ?? string.Empty
        };
        try
        {
            var response = await _client.Value.AddAttachmentAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToAttachmentDto(response.Attachment) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.AddAttachmentAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task RemoveAttachmentAsync(Guid workItemId, Guid attachmentId, CancellationToken ct = default)
    {
        var request = new RemoveAttachmentRequest
        {
            WorkItemId = workItemId.ToString(),
            AttachmentId = attachmentId.ToString(),
            UserId = GetUserId()
        };
        try
        {
            await _client.Value.RemoveAttachmentAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.RemoveAttachmentAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Dependencies ───────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<WorkItemDependencyDto?> AddDependencyAsync(Guid workItemId, AddWorkItemDependencyDto dto, CancellationToken ct = default)
    {
        var request = new AddDependencyRequest
        {
            WorkItemId = workItemId.ToString(),
            UserId = GetUserId(),
            DependsOnWorkItemId = dto.DependsOnWorkItemId.ToString(),
            Type = dto.Type.ToString()
        };
        try
        {
            var response = await _client.Value.AddDependencyAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToDependencyDto(response.Dependency) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.AddDependencyAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task RemoveDependencyAsync(Guid workItemId, Guid dependencyId, CancellationToken ct = default)
    {
        var request = new RemoveDependencyRequest
        {
            WorkItemId = workItemId.ToString(),
            DependencyId = dependencyId.ToString(),
            UserId = GetUserId()
        };
        try
        {
            await _client.Value.RemoveDependencyAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.RemoveDependencyAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Sprints ────────────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<TimeEntryDto?> CreateTimeEntryAsync(Guid workItemId, CreateTimeEntryDto dto, CancellationToken ct = default)
    {
        var request = new CreateTimeEntryRequest
        {
            WorkItemId = workItemId.ToString(),
            UserId = GetUserId(),
            DurationMinutes = dto.DurationMinutes,
            Description = dto.Description ?? string.Empty,
            StartTime = FormatDateTime(dto.StartTime)
        };
        try
        {
            var response = await _client.Value.CreateTimeEntryAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToTimeEntryDto(response.TimeEntry) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.CreateTimeEntryAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task DeleteTimeEntryAsync(Guid workItemId, Guid entryId, CancellationToken ct = default)
    {
        var request = new DeleteTimeEntryRequest
        {
            WorkItemId = workItemId.ToString(),
            EntryId = entryId.ToString(),
            UserId = GetUserId()
        };
        try
        {
            await _client.Value.DeleteTimeEntryAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.DeleteTimeEntryAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<TimeEntryDto?> StartTimerAsync(Guid workItemId, CancellationToken ct = default)
    {
        var request = new StartTimerRequest { WorkItemId = workItemId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.StartTimerAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToTimeEntryDto(response.TimeEntry) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.StartTimerAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<TimeEntryDto?> StopTimerAsync(Guid workItemId, CancellationToken ct = default)
    {
        var request = new StopTimerRequest { WorkItemId = workItemId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.StopTimerAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToTimeEntryDto(response.TimeEntry) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.StopTimerAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Activity ──────────────────────────────────────────────────────────

    private static WorkItemCommentDto? ToCommentDto(WorkItemCommentMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.Id))
            return null;
        return new WorkItemCommentDto
        {
            Id = Guid.Parse(m.Id),
            WorkItemId = Guid.Parse(m.WorkItemId),
            UserId = Guid.Parse(m.UserId),
            DisplayName = m.DisplayName,
            Content = m.Content,
            IsEdited = m.IsEdited,
            IsDeleted = m.IsDeleted,
            DeletedAt = string.IsNullOrEmpty(m.DeletedAt) ? null : ParseDateTime(m.DeletedAt),
            CreatedAt = ParseDateTime(m.CreatedAt),
            UpdatedAt = ParseDateTime(m.UpdatedAt)
        };
    }

    private static ChecklistDto? ToChecklistDto(ChecklistMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.Id))
            return null;
        return new ChecklistDto
        {
            Id = Guid.Parse(m.Id),
            ItemId = Guid.Parse(m.ItemId),
            Title = m.Title,
            Position = m.Position,
            Items = m.Items.Select(ToChecklistItemDto).Where(i => i is not null).Select(i => i!).ToList(),
            CreatedAt = ParseDateTime(m.CreatedAt)
        };
    }

    private static ChecklistItemDto? ToChecklistItemDto(ChecklistItemMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.Id))
            return null;
        return new ChecklistItemDto
        {
            Id = Guid.Parse(m.Id),
            ChecklistId = Guid.Parse(m.ChecklistId),
            Title = m.Title,
            IsCompleted = m.IsCompleted,
            Position = m.Position,
            AssignedToUserId = string.IsNullOrEmpty(m.AssignedToUserId) ? null : Guid.Parse(m.AssignedToUserId),
            CreatedAt = ParseDateTime(m.CreatedAt),
            UpdatedAt = ParseDateTime(m.UpdatedAt)
        };
    }

    private static WorkItemAttachmentDto? ToAttachmentDto(WorkItemAttachmentMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.Id))
            return null;
        return new WorkItemAttachmentDto
        {
            Id = Guid.Parse(m.Id),
            WorkItemId = Guid.Parse(m.WorkItemId),
            FileNodeId = string.IsNullOrEmpty(m.FileNodeId) ? null : Guid.Parse(m.FileNodeId),
            Url = string.IsNullOrEmpty(m.Url) ? null : m.Url,
            FileName = m.FileName,
            FileSize = m.FileSize,
            MimeType = string.IsNullOrEmpty(m.MimeType) ? null : m.MimeType,
            UploadedByUserId = Guid.Parse(m.UploadedByUserId),
            CreatedAt = ParseDateTime(m.CreatedAt)
        };
    }

    private static WorkItemDependencyDto? ToDependencyDto(WorkItemDependencyMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.Id))
            return null;
        return new WorkItemDependencyDto
        {
            Id = Guid.Parse(m.Id),
            WorkItemId = Guid.Parse(m.WorkItemId),
            DependsOnWorkItemId = Guid.Parse(m.DependsOnWorkItemId),
            DependsOnTitle = m.DependsOnTitle,
            Type = Enum.TryParse<DependencyType>(m.Type, out var dt) ? dt : DependencyType.BlockedBy,
            CreatedAt = ParseDateTime(m.CreatedAt)
        };
    }

    private static TimeEntryDto? ToTimeEntryDto(TimeEntryMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.Id))
            return null;
        return new TimeEntryDto
        {
            Id = Guid.Parse(m.Id),
            WorkItemId = Guid.Parse(m.WorkItemId),
            UserId = Guid.Parse(m.UserId),
            StartTime = string.IsNullOrEmpty(m.StartTime) ? null : ParseDateTime(m.StartTime),
            EndTime = string.IsNullOrEmpty(m.EndTime) ? null : ParseDateTime(m.EndTime),
            DurationMinutes = m.DurationMinutes,
            Description = string.IsNullOrEmpty(m.Description) ? null : m.Description,
            CreatedAt = ParseDateTime(m.CreatedAt),
            UpdatedAt = ParseDateTime(m.UpdatedAt)
        };
    }

}
