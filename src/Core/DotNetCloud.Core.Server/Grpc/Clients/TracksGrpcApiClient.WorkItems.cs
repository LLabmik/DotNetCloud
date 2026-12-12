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
    public async Task<IReadOnlyList<SwimlaneDto>> ListWorkItemSwimlanesAsync(Guid workItemId, CancellationToken ct = default)
    {
        var request = new ListWorkItemSwimlanesRequest { WorkItemId = workItemId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.ListWorkItemSwimlanesAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Swimlanes.Select(ToSwimlaneDto).Where(s => s is not null).Select(s => s!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListWorkItemSwimlanesAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<SwimlaneDto?> CreateWorkItemSwimlaneAsync(Guid workItemId, CreateSwimlaneDto dto, CancellationToken ct = default)
    {
        var request = new CreateWorkItemSwimlaneRequest
        {
            WorkItemId = workItemId.ToString(),
            UserId = GetUserId(),
            Title = dto.Title ?? string.Empty,
            Color = dto.Color ?? string.Empty,
            IsDone = dto.IsDone,
            CardLimit = dto.CardLimit ?? 0
        };
        try
        {
            var response = await _client.Value.CreateWorkItemSwimlaneAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToSwimlaneDto(response.Swimlane) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.CreateWorkItemSwimlaneAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<WorkItemDto>> ListWorkItemsAsync(Guid swimlaneId, CancellationToken ct = default)
    {
        var request = new ListWorkItemsRequest { SwimlaneId = swimlaneId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.ListWorkItemsAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.WorkItems.Select(ToWorkItemDto).Where(w => w is not null).Select(w => w!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListWorkItemsAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<WorkItemDto?> GetWorkItemAsync(Guid workItemId, CancellationToken ct = default)
    {
        var request = new GetWorkItemRequest { WorkItemId = workItemId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.GetWorkItemAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToWorkItemDto(response.WorkItem) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetWorkItemAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<WorkItemDto?> GetWorkItemByNumberAsync(Guid productId, int itemNumber, CancellationToken ct = default)
    {
        var request = new GetWorkItemByNumberRequest
        {
            ProductId = productId.ToString(),
            ItemNumber = itemNumber,
            UserId = GetUserId()
        };
        try
        {
            var response = await _client.Value.GetWorkItemByNumberAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToWorkItemDto(response.WorkItem) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetWorkItemByNumberAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<WorkItemDto?> UpdateWorkItemAsync(Guid workItemId, UpdateWorkItemDto dto, CancellationToken ct = default)
    {
        var request = new UpdateWorkItemRequest
        {
            WorkItemId = workItemId.ToString(),
            UserId = GetUserId(),
            Title = dto.Title ?? string.Empty,
            Description = dto.Description ?? string.Empty,
            Priority = dto.Priority?.ToString() ?? string.Empty,
            StartDate = FormatDateTime(dto.StartDate),
            DueDate = FormatDateTime(dto.DueDate),
            StoryPoints = dto.StoryPoints ?? 0,
            IsArchived = dto.IsArchived ?? false,
            MilestoneId = dto.MilestoneId?.ToString() ?? string.Empty,
            Etag = dto.ETag ?? string.Empty
        };
        try
        {
            var response = await _client.Value.UpdateWorkItemAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToWorkItemDto(response.WorkItem) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.UpdateWorkItemAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task DeleteWorkItemAsync(Guid workItemId, CancellationToken ct = default)
    {
        var request = new DeleteWorkItemRequest { WorkItemId = workItemId.ToString(), UserId = GetUserId() };
        try
        {
            await _client.Value.DeleteWorkItemAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.DeleteWorkItemAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<WorkItemDto?> MoveWorkItemAsync(Guid workItemId, MoveWorkItemDto dto, CancellationToken ct = default)
    {
        var request = new MoveWorkItemRequest
        {
            WorkItemId = workItemId.ToString(),
            UserId = GetUserId(),
            TargetSwimlaneId = dto.TargetSwimlaneId.ToString(),
            Position = dto.Position ?? 0,
            EnforceWipLimit = dto.EnforceWipLimit ?? false
        };
        try
        {
            var response = await _client.Value.MoveWorkItemAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToWorkItemDto(response.WorkItem) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.MoveWorkItemAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<WorkItemDto>> GetChildWorkItemsAsync(Guid parentWorkItemId, CancellationToken ct = default)
    {
        var request = new GetChildWorkItemsRequest { ParentWorkItemId = parentWorkItemId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.GetChildWorkItemsAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.WorkItems.Select(ToWorkItemDto).Where(w => w is not null).Select(w => w!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetChildWorkItemsAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<WorkItemDto>> ListDeletedWorkItemsAsync(Guid productId, CancellationToken ct = default)
    {
        var request = new ListDeletedWorkItemsRequest { ProductId = productId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.ListDeletedWorkItemsAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.WorkItems.Select(ToWorkItemDto).Where(w => w is not null).Select(w => w!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListDeletedWorkItemsAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<WorkItemDto?> RestoreWorkItemAsync(Guid workItemId, CancellationToken ct = default)
    {
        var request = new RestoreWorkItemRequest { WorkItemId = workItemId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.RestoreWorkItemAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToWorkItemDto(response.WorkItem) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.RestoreWorkItemAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task PermanentDeleteWorkItemAsync(Guid workItemId, CancellationToken ct = default)
    {
        var request = new PermanentDeleteWorkItemRequest { WorkItemId = workItemId.ToString(), UserId = GetUserId() };
        try
        {
            await _client.Value.PermanentDeleteWorkItemAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.PermanentDeleteWorkItemAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<int> EmptyWorkItemTrashAsync(Guid productId, CancellationToken ct = default)
    {
        var request = new EmptyWorkItemTrashRequest { ProductId = productId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.EmptyWorkItemTrashAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? response.DeletedCount : 0;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.EmptyWorkItemTrashAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Export ──────────────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<byte[]> ExportWorkItemsCsvAsync(Guid productId, Guid? swimlaneId = null, Guid? labelId = null, Priority? priority = null, CancellationToken ct = default)
    {
        var request = new ExportWorkItemsCsvRequest
        {
            ProductId = productId.ToString(),
            UserId = GetUserId(),
            SwimlaneId = swimlaneId?.ToString() ?? string.Empty,
            LabelId = labelId?.ToString() ?? string.Empty,
            Priority = priority?.ToString() ?? string.Empty
        };
        try
        {
            var response = await _client.Value.ExportWorkItemsCsvAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? response.CsvData.ToByteArray() : [];
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ExportWorkItemsCsvAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Watchers ───────────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<int> WatchWorkItemAsync(Guid workItemId, CancellationToken ct = default)
    {
        var request = new WatchWorkItemRequest { WorkItemId = workItemId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.WatchWorkItemAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? response.Count : 0;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.WatchWorkItemAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<int> UnwatchWorkItemAsync(Guid workItemId, CancellationToken ct = default)
    {
        var request = new UnwatchWorkItemRequest { WorkItemId = workItemId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.UnwatchWorkItemAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? response.Count : 0;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.UnwatchWorkItemAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Assignments ────────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task AddLabelToWorkItemAsync(Guid workItemId, Guid labelId, CancellationToken ct = default)
    {
        var request = new AddLabelToWorkItemRequest
        {
            WorkItemId = workItemId.ToString(),
            UserId = GetUserId(),
            LabelId = labelId.ToString()
        };
        try
        {
            await _client.Value.AddLabelToWorkItemAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.AddLabelToWorkItemAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task RemoveLabelFromWorkItemAsync(Guid workItemId, Guid labelId, CancellationToken ct = default)
    {
        var request = new RemoveLabelFromWorkItemRequest
        {
            WorkItemId = workItemId.ToString(),
            UserId = GetUserId(),
            LabelId = labelId.ToString()
        };
        try
        {
            await _client.Value.RemoveLabelFromWorkItemAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.RemoveLabelFromWorkItemAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Comments ───────────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<int> BulkWorkItemActionAsync(Guid productId, BulkWorkItemActionDto dto, CancellationToken ct = default)
    {
        var request = new BulkWorkItemActionRequest
        {
            ProductId = productId.ToString(),
            UserId = GetUserId(),
            Action = dto.Action ?? string.Empty,
            TargetSwimlaneId = dto.TargetSwimlaneId?.ToString() ?? string.Empty,
            LabelId = dto.LabelId?.ToString() ?? string.Empty,
            AssigneeUserId = dto.AssigneeUserId?.ToString() ?? string.Empty,
            Priority = dto.Priority?.ToString() ?? string.Empty,
            SprintId = dto.SprintId?.ToString() ?? string.Empty
        };
        request.WorkItemIds.AddRange(dto.WorkItemIds.Select(id => id.ToString()));
        try
        {
            var response = await _client.Value.BulkWorkItemActionAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? response.AffectedCount : 0;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.BulkWorkItemActionAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<WorkItemDto>> ListProductWorkItemsAsync(Guid productId, Guid? swimlaneId = null, Guid? labelId = null, Priority? priority = null, CancellationToken ct = default)
    {
        var request = new ListProductWorkItemsRequest
        {
            ProductId = productId.ToString(),
            UserId = GetUserId(),
            SwimlaneId = swimlaneId?.ToString() ?? string.Empty,
            LabelId = labelId?.ToString() ?? string.Empty,
            Priority = priority?.ToString() ?? string.Empty
        };
        try
        {
            var response = await _client.Value.ListProductWorkItemsAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.WorkItems.Select(ToWorkItemDto).Where(w => w is not null).Select(w => w!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListProductWorkItemsAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Teams ─────────────────────────────────────────────────────────────

    private static WorkItemDto? ToWorkItemDto(WorkItemMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.Id))
            return null;
        return new WorkItemDto
        {
            Id = Guid.Parse(m.Id),
            ProductId = Guid.Parse(m.ProductId),
            ParentWorkItemId = string.IsNullOrEmpty(m.ParentWorkItemId) ? null : Guid.Parse(m.ParentWorkItemId),
            Type = Enum.TryParse<WorkItemType>(m.Type, out var type) ? type : WorkItemType.Item,
            SwimlaneId = string.IsNullOrEmpty(m.SwimlaneId) ? null : Guid.Parse(m.SwimlaneId),
            SwimlaneTitle = string.IsNullOrEmpty(m.SwimlaneTitle) ? null : m.SwimlaneTitle,
            ItemNumber = m.ItemNumber,
            Title = m.Title,
            Description = m.Description,
            Position = m.Position,
            Priority = Enum.TryParse<Priority>(m.Priority, out var pri) ? pri : Priority.None,
            StartDate = string.IsNullOrEmpty(m.StartDate) ? null : ParseDateTime(m.StartDate),
            DueDate = string.IsNullOrEmpty(m.DueDate) ? null : ParseDateTime(m.DueDate),
            StoryPoints = m.StoryPoints == 0 ? null : m.StoryPoints,
            IsArchived = m.IsArchived,
            CommentCount = m.CommentCount,
            AttachmentCount = m.AttachmentCount,
            SprintId = string.IsNullOrEmpty(m.SprintId) ? null : Guid.Parse(m.SprintId),
            SprintTitle = string.IsNullOrEmpty(m.SprintTitle) ? null : m.SprintTitle,
            TotalTrackedMinutes = m.TotalTrackedMinutes == 0 ? null : m.TotalTrackedMinutes,
            MilestoneId = string.IsNullOrEmpty(m.MilestoneId) ? null : Guid.Parse(m.MilestoneId),
            MilestoneTitle = string.IsNullOrEmpty(m.MilestoneTitle) ? null : m.MilestoneTitle,
            ETag = m.Etag,
            CreatedAt = ParseDateTime(m.CreatedAt),
            UpdatedAt = ParseDateTime(m.UpdatedAt),
            DeletedAt = string.IsNullOrEmpty(m.DeletedAt) ? null : ParseDateTime(m.DeletedAt),
            DeletedByUserId = string.IsNullOrEmpty(m.DeletedByUserId) ? null : Guid.Parse(m.DeletedByUserId),
            DeletedByDisplayName = string.IsNullOrEmpty(m.DeletedByDisplayName) ? null : m.DeletedByDisplayName,
            Assignments = m.Assignments.Select(a => new WorkItemAssignmentDto
            {
                UserId = Guid.Parse(a.UserId),
                DisplayName = a.DisplayName,
                AssignedAt = ParseDateTime(a.AssignedAt)
            }).ToList(),
            Labels = m.Labels.Select(l => new LabelDto
            {
                Id = Guid.Parse(l.Id),
                ProductId = Guid.Parse(l.ProductId),
                Title = l.Title,
                Color = l.Color,
                CreatedAt = ParseDateTime(l.CreatedAt)
            }).ToList(),
            ChildWorkItems = m.ChildWorkItems?.Select(c => ToWorkItemDto(c)!).Where(c => c is not null).ToList(),
            Checklists = m.Checklists?.Select(c => ToChecklistDto(c)!).Where(c => c is not null).ToList(),
            CustomFields = m.CustomFields.Select(cf => new WorkItemFieldValueDto
            {
                Id = Guid.Parse(cf.Id),
                WorkItemId = Guid.Parse(cf.WorkItemId),
                CustomFieldId = Guid.Parse(cf.CustomFieldId),
                CustomFieldName = cf.CustomFieldName,
                FieldType = Enum.TryParse<CustomFieldType>(cf.FieldType, out var cft) ? cft : CustomFieldType.Text,
                Value = cf.Value,
                UpdatedAt = ParseDateTime(cf.UpdatedAt)
            }).ToList()
        };
    }

}
