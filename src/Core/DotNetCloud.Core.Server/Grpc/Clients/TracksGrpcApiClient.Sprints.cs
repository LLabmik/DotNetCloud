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
    public async Task<IReadOnlyList<SprintDto>> ListSprintsAsync(Guid epicId, CancellationToken ct = default)
    {
        var request = new ListSprintsRequest { EpicId = epicId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.ListSprintsAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Sprints.Select(ToSprintDto).Where(s => s is not null).Select(s => s!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListSprintsAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<SprintDto?> GetSprintAsync(Guid sprintId, CancellationToken ct = default)
    {
        var request = new GetSprintRequest { SprintId = sprintId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.GetSprintAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToSprintDto(response.Sprint) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetSprintAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<SprintDto?> CreateSprintAsync(Guid epicId, CreateSprintDto dto, CancellationToken ct = default)
    {
        var request = new CreateSprintRequest
        {
            EpicId = epicId.ToString(),
            UserId = GetUserId(),
            Title = dto.Title ?? string.Empty,
            Goal = dto.Goal ?? string.Empty,
            StartDate = FormatDateTime(dto.StartDate),
            EndDate = FormatDateTime(dto.EndDate),
            TargetStoryPoints = dto.TargetStoryPoints ?? 0,
            DurationWeeks = dto.DurationWeeks ?? 0
        };
        try
        {
            var response = await _client.Value.CreateSprintAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToSprintDto(response.Sprint) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.CreateSprintAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<SprintDto?> UpdateSprintAsync(Guid sprintId, UpdateSprintDto dto, CancellationToken ct = default)
    {
        var request = new UpdateSprintRequest
        {
            SprintId = sprintId.ToString(),
            UserId = GetUserId(),
            Title = dto.Title ?? string.Empty,
            Goal = dto.Goal ?? string.Empty,
            StartDate = FormatDateTime(dto.StartDate),
            EndDate = FormatDateTime(dto.EndDate),
            TargetStoryPoints = dto.TargetStoryPoints ?? 0
        };
        try
        {
            var response = await _client.Value.UpdateSprintAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToSprintDto(response.Sprint) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.UpdateSprintAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task DeleteSprintAsync(Guid sprintId, CancellationToken ct = default)
    {
        var request = new DeleteSprintRequest { SprintId = sprintId.ToString(), UserId = GetUserId() };
        try
        {
            await _client.Value.DeleteSprintAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.DeleteSprintAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<SprintDto?> StartSprintAsync(Guid sprintId, CancellationToken ct = default)
    {
        var request = new StartSprintRequest { SprintId = sprintId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.StartSprintAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToSprintDto(response.Sprint) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.StartSprintAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<SprintDto?> CompleteSprintAsync(Guid sprintId, CancellationToken ct = default)
    {
        var request = new CompleteSprintRequest { SprintId = sprintId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.CompleteSprintAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToSprintDto(response.Sprint) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.CompleteSprintAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task AddItemToSprintAsync(Guid sprintId, Guid itemId, CancellationToken ct = default)
    {
        var request = new AddItemToSprintRequest
        {
            SprintId = sprintId.ToString(),
            ItemId = itemId.ToString(),
            UserId = GetUserId()
        };
        try
        {
            await _client.Value.AddItemToSprintAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.AddItemToSprintAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task RemoveItemFromSprintAsync(Guid sprintId, Guid itemId, CancellationToken ct = default)
    {
        var request = new RemoveItemFromSprintRequest
        {
            SprintId = sprintId.ToString(),
            ItemId = itemId.ToString(),
            UserId = GetUserId()
        };
        try
        {
            await _client.Value.RemoveItemFromSprintAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.RemoveItemFromSprintAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<WorkItemDto>> GetBacklogItemsAsync(Guid epicId, CancellationToken ct = default)
    {
        var request = new GetBacklogItemsRequest { EpicId = epicId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.GetBacklogItemsAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.WorkItems.Select(ToWorkItemDto).Where(w => w is not null).Select(w => w!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetBacklogItemsAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Sprint Planning ────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<IReadOnlyList<SprintDto>> CreateSprintPlanAsync(Guid epicId, CreateSprintPlanDto dto, CancellationToken ct = default)
    {
        var request = new CreateSprintPlanRequest
        {
            EpicId = epicId.ToString(),
            UserId = GetUserId(),
            NumberOfSprints = dto.NumberOfSprints,
            SprintDurationWeeks = dto.SprintDurationWeeks,
            StartDate = FormatDateTime(dto.StartDate)
        };
        try
        {
            var response = await _client.Value.CreateSprintPlanAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Sprints.Select(ToSprintDto).Where(s => s is not null).Select(s => s!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.CreateSprintPlanAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SprintDto>> GetSprintPlanAsync(Guid epicId, CancellationToken ct = default)
    {
        var request = new GetSprintPlanRequest { EpicId = epicId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.GetSprintPlanAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Sprints.Select(ToSprintDto).Where(s => s is not null).Select(s => s!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetSprintPlanAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SprintDto>> AdjustSprintDatesAsync(Guid sprintId, AdjustSprintDto dto, CancellationToken ct = default)
    {
        var request = new AdjustSprintRequest
        {
            SprintId = sprintId.ToString(),
            UserId = GetUserId(),
            DurationWeeks = dto.DurationWeeks ?? 0,
            StartDate = FormatDateTime(dto.StartDate),
            EndDate = FormatDateTime(dto.EndDate)
        };
        try
        {
            var response = await _client.Value.AdjustSprintAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Sprints.Select(ToSprintDto).Where(s => s is not null).Select(s => s!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.AdjustSprintDatesAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Time Entries ───────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<SprintReportDto?> GetSprintReportAsync(Guid sprintId, CancellationToken ct = default)
    {
        var request = new GetSprintReportRequest { SprintId = sprintId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.GetSprintReportAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToSprintReportDto(response.Report) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetSprintReportAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<SprintCapacityDto?> GetSprintCapacityAsync(Guid sprintId, CancellationToken ct = default)
    {
        var request = new GetSprintCapacityRequest { SprintId = sprintId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.GetSprintCapacityAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToSprintCapacityDto(response.Capacity) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetSprintCapacityAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Sprint & Review Discussions ───────────────────────────────────────

    /// <inheritdoc />
    public async Task<IReadOnlyList<SprintDiscussionDto>> ListSprintDiscussionsAsync(Guid sprintId, int skip = 0, int take = 50, CancellationToken ct = default)
    {
        var request = new ListSprintDiscussionsRequest { SprintId = sprintId.ToString(), Skip = skip, Take = take };
        try
        {
            var response = await _client.Value.ListSprintDiscussionsAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Messages.Select(ToSprintDiscussionDto).Where(d => d is not null).Select(d => d!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListSprintDiscussionsAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<SprintDiscussionDto?> SendSprintDiscussionAsync(Guid sprintId, string content, CancellationToken ct = default)
    {
        var request = new SendSprintDiscussionRequest { SprintId = sprintId.ToString(), UserId = GetUserId(), Content = content };
        try
        {
            var response = await _client.Value.SendSprintDiscussionAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return ToSprintDiscussionDto(response);
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.SendSprintDiscussionAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    private static SprintDto? ToSprintDto(SprintMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.Id))
            return null;
        return new SprintDto
        {
            Id = Guid.Parse(m.Id),
            EpicId = Guid.Parse(m.EpicId),
            Title = m.Title,
            Goal = string.IsNullOrEmpty(m.Goal) ? null : m.Goal,
            StartDate = string.IsNullOrEmpty(m.StartDate) ? null : ParseDateTime(m.StartDate),
            EndDate = string.IsNullOrEmpty(m.EndDate) ? null : ParseDateTime(m.EndDate),
            Status = Enum.TryParse<SprintStatus>(m.Status, out var status) ? status : SprintStatus.Planning,
            TargetStoryPoints = m.TargetStoryPoints == 0 ? null : m.TargetStoryPoints,
            DurationWeeks = m.DurationWeeks == 0 ? null : m.DurationWeeks,
            PlannedOrder = m.PlannedOrder == 0 ? null : m.PlannedOrder,
            ItemCount = m.ItemCount,
            TotalStoryPoints = m.TotalStoryPoints,
            CompletedStoryPoints = m.CompletedStoryPoints,
            CreatedAt = ParseDateTime(m.CreatedAt),
            UpdatedAt = ParseDateTime(m.UpdatedAt)
        };
    }

    private static SprintVelocityDto? ToSprintVelocityDto(SprintVelocityMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.SprintId))
            return null;
        return new SprintVelocityDto
        {
            SprintId = Guid.Parse(m.SprintId),
            SprintTitle = m.SprintTitle,
            CompletedStoryPoints = m.CompletedStoryPoints,
            TotalStoryPoints = m.TotalStoryPoints
        };
    }

    private static SprintReportDto? ToSprintReportDto(SprintReportMessage? m)
    {
        if (m is null || m.Sprint is null)
            return null;
        return new SprintReportDto
        {
            Sprint = ToSprintDto(m.Sprint)!,
            CompletedItems = m.CompletedItems,
            IncompleteItems = m.IncompleteItems,
            CompletedStoryPoints = m.CompletedStoryPoints,
            TotalStoryPoints = m.TotalStoryPoints
        };
    }

    private static SprintDiscussionDto? ToSprintDiscussionDto(SprintDiscussionMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.Id))
            return null;
        return new SprintDiscussionDto(
            Id: Guid.Parse(m.Id),
            SprintId: string.IsNullOrEmpty(m.SprintId) ? null : Guid.Parse(m.SprintId),
            ReviewSessionId: string.IsNullOrEmpty(m.ReviewSessionId) ? null : Guid.Parse(m.ReviewSessionId),
            UserId: Guid.Parse(m.UserId),
            UserDisplayName: m.UserDisplayName,
            Content: m.Content,
            CreatedAt: ParseDateTime(m.CreatedAt)
        );
    }

    private static SprintCapacityDto? ToSprintCapacityDto(SprintCapacityMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.SprintId))
            return null;
        return new SprintCapacityDto
        {
            SprintId = Guid.Parse(m.SprintId),
            SprintTitle = m.SprintTitle,
            TotalStoryPoints = m.TotalStoryPoints,
            TargetStoryPoints = m.TargetStoryPoints,
            CompletedStoryPoints = m.CompletedStoryPoints
        };
    }

    // ─── Work Item Create Helpers ──────────────────────────────────────────

}
