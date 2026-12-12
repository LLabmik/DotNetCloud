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
    public async Task<IReadOnlyList<ActivityDto>> GetProductActivityAsync(Guid productId, int skip = 0, int take = 50, CancellationToken ct = default)
    {
        var request = new GetProductActivityRequest
        {
            ProductId = productId.ToString(),
            UserId = GetUserId(),
            Skip = skip,
            Take = take
        };
        try
        {
            var response = await _client.Value.GetProductActivityAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Activities.Select(ToActivityDto).Where(a => a is not null).Select(a => a!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetProductActivityAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ActivityDto>> GetWorkItemActivityAsync(Guid workItemId, int skip = 0, int take = 50, CancellationToken ct = default)
    {
        var request = new GetWorkItemActivityRequest
        {
            WorkItemId = workItemId.ToString(),
            UserId = GetUserId(),
            Skip = skip,
            Take = take
        };
        try
        {
            var response = await _client.Value.GetWorkItemActivityAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Activities.Select(ToActivityDto).Where(a => a is not null).Select(a => a!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetWorkItemActivityAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Analytics ─────────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<ProductAnalyticsDto?> GetProductAnalyticsAsync(Guid productId, CancellationToken ct = default)
    {
        var request = new GetProductAnalyticsRequest { ProductId = productId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.GetProductAnalyticsAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToProductAnalyticsDto(response.Analytics) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetProductAnalyticsAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SprintVelocityDto>> GetVelocityDataAsync(Guid productId, CancellationToken ct = default)
    {
        var request = new GetVelocityDataRequest { ProductId = productId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.GetVelocityDataAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Velocities.Select(ToSprintVelocityDto).Where(v => v is not null).Select(v => v!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetVelocityDataAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<SprintBurndownDto?> GetBurndownDataAsync(Guid sprintId, CancellationToken ct = default)
    {
        var request = new GetBurndownDataRequest { SprintId = sprintId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.GetBurndownDataAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToBurndownDto(response.Burndown) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetBurndownDataAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<ProductDashboardDto?> GetProductDashboardAsync(Guid productId, CancellationToken ct = default)
    {
        var request = new GetProductDashboardRequest { ProductId = productId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.GetProductDashboardAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToProductDashboardDto(response.Dashboard) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetProductDashboardAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Bulk Actions ──────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<RoadmapDataDto?> GetRoadmapDataAsync(Guid productId, CancellationToken ct = default)
    {
        var request = new GetRoadmapDataRequest { ProductId = productId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.GetRoadmapDataAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToRoadmapDataDto(response.Roadmap) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetRoadmapDataAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Automation Rules ──────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<ProductCapacityDto?> GetProductCapacityAsync(Guid productId, CancellationToken ct = default)
    {
        var request = new GetProductCapacityRequest { ProductId = productId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.GetProductCapacityAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToProductCapacityDto(response.Capacity) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetProductCapacityAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    private static ActivityDto? ToActivityDto(ActivityMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.Id))
            return null;
        return new ActivityDto
        {
            Id = Guid.Parse(m.Id),
            ProductId = Guid.Parse(m.ProductId),
            UserId = Guid.Parse(m.UserId),
            DisplayName = m.DisplayName,
            Action = m.Action,
            EntityType = m.EntityType,
            EntityId = Guid.Parse(m.EntityId),
            Details = string.IsNullOrEmpty(m.Details) ? null : m.Details,
            CreatedAt = ParseDateTime(m.CreatedAt)
        };
    }

    private static ProductAnalyticsDto? ToProductAnalyticsDto(ProductAnalyticsMessage? m)
    {
        if (m is null)
            return null;
        return new ProductAnalyticsDto
        {
            TotalItems = m.TotalItems,
            TotalEpics = m.TotalEpics,
            TotalFeatures = m.TotalFeatures,
            ItemsCompletedThisWeek = m.ItemsCompletedThisWeek,
            ActiveSprints = m.ActiveSprints,
            AvgCycleTimeDays = m.AvgCycleTimeDays,
            DailyCompletions = m.DailyCompletions.Select(dc => new DailyCompletionDto
            {
                Date = ParseDateTime(dc.Date),
                CompletedCount = dc.CompletedCount
            }).ToList()
        };
    }

    private static SprintBurndownDto? ToBurndownDto(BurndownMessage? m)
    {
        if (m is null)
            return null;
        return new SprintBurndownDto
        {
            TotalStoryPoints = m.TotalStoryPoints,
            Points = m.Points.Select(p => new BurndownPointDto
            {
                Date = ParseDateTime(p.Date),
                RemainingStoryPoints = p.RemainingStoryPoints
            }).ToList()
        };
    }

    private static ProductDashboardDto? ToProductDashboardDto(ProductDashboardMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.ProductId))
            return null;
        return new ProductDashboardDto
        {
            ProductId = Guid.Parse(m.ProductId),
            ProductName = m.ProductName,
            TotalItems = m.TotalItems,
            TotalEpics = m.TotalEpics,
            TotalFeatures = m.TotalFeatures,
            ActiveSprints = m.ActiveSprints,
            AvgCycleTimeDays = m.AvgCycleTimeDays,
            ItemsCompletedThisWeek = m.ItemsCompletedThisWeek,
            UnassignedItems = m.UnassignedItems,
            StatusBreakdown = m.StatusBreakdown.Select(sb => new StatusBreakdownDto
            {
                SwimlaneId = Guid.Parse(sb.SwimlaneId),
                SwimlaneTitle = sb.SwimlaneTitle,
                Color = sb.Color,
                Count = sb.Count
            }).ToList(),
            PriorityBreakdown = m.PriorityBreakdown.Select(pb => new PriorityBreakdownDto
            {
                Priority = Enum.TryParse<Priority>(pb.Priority, out var pri) ? pri : Priority.None,
                Count = pb.Count
            }).ToList(),
            Workload = m.Workload.Select(w => new WorkloadDto
            {
                UserId = Guid.Parse(w.UserId),
                DisplayName = w.DisplayName,
                AssignedItems = w.AssignedItems,
                TotalStoryPoints = w.TotalStoryPoints
            }).ToList(),
            RecentlyUpdated = m.RecentlyUpdated.Select(ru => new RecentlyUpdatedItemDto
            {
                Id = Guid.Parse(ru.Id),
                ItemNumber = ru.ItemNumber,
                Title = ru.Title,
                Type = Enum.TryParse<WorkItemType>(ru.Type, out var wtype) ? wtype : WorkItemType.Item,
                Priority = Enum.TryParse<Priority>(ru.Priority, out var rpri) ? rpri : Priority.None,
                SwimlaneTitle = string.IsNullOrEmpty(ru.SwimlaneTitle) ? null : ru.SwimlaneTitle,
                SprintId = string.IsNullOrEmpty(ru.SprintId) ? null : Guid.Parse(ru.SprintId),
                SprintTitle = string.IsNullOrEmpty(ru.SprintTitle) ? null : ru.SprintTitle,
                UpdatedAt = ParseDateTime(ru.UpdatedAt)
            }).ToList(),
            UpcomingDueDates = m.UpcomingDueDates.Select(ud => new UpcomingDueDateDto
            {
                Id = Guid.Parse(ud.Id),
                ItemNumber = ud.ItemNumber,
                Title = ud.Title,
                Type = Enum.TryParse<WorkItemType>(ud.Type, out var utype) ? utype : WorkItemType.Item,
                Priority = Enum.TryParse<Priority>(ud.Priority, out var upri) ? upri : Priority.None,
                SwimlaneTitle = string.IsNullOrEmpty(ud.SwimlaneTitle) ? null : ud.SwimlaneTitle,
                DueDate = ParseDateTime(ud.DueDate)
            }).ToList()
        };
    }

    private static RoadmapDataDto? ToRoadmapDataDto(RoadmapDataMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.ProductId))
            return null;
        return new RoadmapDataDto
        {
            ProductId = Guid.Parse(m.ProductId),
            ProductName = m.ProductName,
            Items = m.Items.Select(i => new RoadmapItemDto
            {
                Id = Guid.Parse(i.Id),
                ItemNumber = i.ItemNumber,
                Title = i.Title,
                Type = Enum.TryParse<WorkItemType>(i.Type, out var wtype) ? wtype : WorkItemType.Item,
                Priority = Enum.TryParse<Priority>(i.Priority, out var pri) ? pri : Priority.None,
                SwimlaneTitle = string.IsNullOrEmpty(i.SwimlaneTitle) ? null : i.SwimlaneTitle,
                SwimlaneColor = string.IsNullOrEmpty(i.SwimlaneColor) ? null : i.SwimlaneColor,
                StartDate = string.IsNullOrEmpty(i.StartDate) ? null : ParseDateTime(i.StartDate),
                DueDate = string.IsNullOrEmpty(i.DueDate) ? null : ParseDateTime(i.DueDate),
                MilestoneId = string.IsNullOrEmpty(i.MilestoneId) ? null : Guid.Parse(i.MilestoneId),
                MilestoneTitle = string.IsNullOrEmpty(i.MilestoneTitle) ? null : i.MilestoneTitle,
                DependencyIds = i.DependencyIds.Select(Guid.Parse).ToList(),
                AssigneeUserId = string.IsNullOrEmpty(i.AssigneeUserId) ? null : Guid.Parse(i.AssigneeUserId),
                AssigneeDisplayName = string.IsNullOrEmpty(i.AssigneeDisplayName) ? null : i.AssigneeDisplayName
            }).ToList(),
            Milestones = m.Milestones.Select(ml => new MilestoneDto
            {
                Id = Guid.Parse(ml.Id),
                ProductId = Guid.Parse(ml.ProductId),
                Title = ml.Title,
                Description = string.IsNullOrEmpty(ml.Description) ? null : ml.Description,
                DueDate = string.IsNullOrEmpty(ml.DueDate) ? null : ParseDateTime(ml.DueDate),
                Status = Enum.TryParse<MilestoneStatus>(ml.Status, out var mstat) ? mstat : MilestoneStatus.Upcoming,
                Color = string.IsNullOrEmpty(ml.Color) ? null : ml.Color,
                WorkItemCount = ml.WorkItemCount,
                CompletedWorkItemCount = ml.CompletedWorkItemCount,
                CreatedAt = ParseDateTime(ml.CreatedAt),
                UpdatedAt = ParseDateTime(ml.UpdatedAt)
            }).ToList()
        };
    }

    private static ProductCapacityDto? ToProductCapacityDto(ProductCapacityMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.ProductId))
            return null;
        return new ProductCapacityDto
        {
            ProductId = Guid.Parse(m.ProductId),
            Members = m.Members.Select(mc => new MemberCapacityDto
            {
                UserId = Guid.Parse(mc.UserId),
                DisplayName = mc.DisplayName,
                AssignedStoryPoints = mc.AssignedStoryPoints,
                AssignedItemCount = mc.AssignedItemCount,
                CapacityPercent = mc.CapacityPercent,
                SprintTitles = mc.SprintTitles.ToList()
            }).ToList(),
            TotalAssignedStoryPoints = m.TotalAssignedStoryPoints,
            TotalMembers = m.TotalMembers,
            OverloadedMembers = m.OverloadedMembers
        };
    }

}
