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

/// <summary>
/// Options for the Tracks gRPC client used by the Core Server.
/// </summary>
public sealed class TracksGrpcClientOptions
{
    /// <summary>The section name in appsettings.json.</summary>
    public const string SectionName = "TracksGrpc";
    /// <summary>The gRPC address of the Tracks module.</summary>
    public string TracksModuleAddress { get; set; } = "http://localhost:5011";
    /// <summary>Timeout for gRPC calls. Default: 30 seconds.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// gRPC implementation of <see cref="ITracksApiClient"/>.
/// Calls the Tracks module's gRPC service.
/// </summary>
public sealed partial class TracksGrpcApiClient : ITracksApiClient, IDisposable
{
    private readonly TracksGrpcClientOptions _options;
    private readonly ModuleEndpointProvider _endpointProvider;
    private readonly Supervisor.IModuleGrpcChannelProvider _channelManager;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ILogger<TracksGrpcApiClient> _logger;
    private readonly Lazy<GrpcChannel> _channel;
    private readonly Lazy<TracksGrpcService.TracksGrpcServiceClient> _client;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="TracksGrpcApiClient"/> class.</summary>
    public TracksGrpcApiClient(
        IOptions<TracksGrpcClientOptions> options,
        ModuleEndpointProvider endpointProvider,
        Supervisor.IModuleGrpcChannelProvider channelManager,
        IHttpContextAccessor httpContextAccessor,
        ILogger<TracksGrpcApiClient> logger)
    {
        _options = options.Value;
        _endpointProvider = endpointProvider;
        _channelManager = channelManager;
        _httpContextAccessor = httpContextAccessor;
        _logger = logger;
        _channel = new Lazy<GrpcChannel>(CreateChannel);
        _client = new Lazy<TracksGrpcService.TracksGrpcServiceClient>(
            () => new TracksGrpcService.TracksGrpcServiceClient(_channel.Value));
    }

    private string GetUserId()
    {
        var userId = _httpContextAccessor.HttpContext?.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        return !string.IsNullOrEmpty(userId) ? userId : Guid.Empty.ToString();
    }

    private GrpcChannel CreateChannel()
    {
        var address = _endpointProvider.GetEndpoint("dotnetcloud.tracks");
        _logger.LogInformation("TracksGrpcApiClient connecting to {Address}", address);
        // Managed channel: it attaches the supervisor-issued credential the module host requires.
        return _channelManager.GetOrCreateChannel("dotnetcloud.tracks", address);
    }

    // ─── Products ───────────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<WorkItemDto?> CreateEpicAsync(Guid swimlaneId, CreateWorkItemDto dto, CancellationToken ct = default)
    {
        var request = new CreateEpicRequest
        {
            SwimlaneId = swimlaneId.ToString(),
            UserId = GetUserId()
        };
        PopulateCreateWorkItemRequest(dto, request);
        return await CreateWorkItemInternalAsync(
            () => _client.Value.CreateEpicAsync(request, DeadlineHeaders(ct)).ResponseAsync, ct, "CreateEpicAsync");
    }

    /// <inheritdoc />
    public async Task<WorkItemDto?> CreateFeatureAsync(Guid swimlaneId, CreateWorkItemDto dto, CancellationToken ct = default)
    {
        var request = new CreateFeatureRequest
        {
            SwimlaneId = swimlaneId.ToString(),
            UserId = GetUserId()
        };
        PopulateCreateWorkItemRequest(dto, request);
        return await CreateWorkItemInternalAsync(
            () => _client.Value.CreateFeatureAsync(request, DeadlineHeaders(ct)).ResponseAsync, ct, "CreateFeatureAsync");
    }

    /// <inheritdoc />
    public async Task<WorkItemDto?> CreateItemAsync(Guid swimlaneId, CreateWorkItemDto dto, CancellationToken ct = default)
    {
        var request = new CreateItemRequest
        {
            SwimlaneId = swimlaneId.ToString(),
            UserId = GetUserId()
        };
        PopulateCreateWorkItemRequest(dto, request);
        return await CreateWorkItemInternalAsync(
            () => _client.Value.CreateItemAsync(request, DeadlineHeaders(ct)).ResponseAsync, ct, "CreateItemAsync");
    }

    /// <inheritdoc />
    public async Task<WorkItemDto?> CreateSubItemAsync(Guid parentItemId, CreateWorkItemDto dto, CancellationToken ct = default)
    {
        var request = new CreateSubItemRequest
        {
            ParentItemId = parentItemId.ToString(),
            UserId = GetUserId()
        };
        PopulateCreateWorkItemRequest(dto, request);
        return await CreateWorkItemInternalAsync(
            () => _client.Value.CreateSubItemAsync(request, DeadlineHeaders(ct)).ResponseAsync, ct, "CreateSubItemAsync");
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> GetWatchersAsync(Guid workItemId, CancellationToken ct = default)
    {
        var request = new GetWatchersRequest { WorkItemId = workItemId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.GetWatchersAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.WatcherUserIds.Select(Guid.Parse).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetWatchersAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task AssignUserAsync(Guid workItemId, Guid userId, CancellationToken ct = default)
    {
        var request = new AssignUserRequest
        {
            WorkItemId = workItemId.ToString(),
            UserId = GetUserId(),
            AssigneeUserId = userId.ToString()
        };
        try
        {
            await _client.Value.AssignUserAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.AssignUserAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task UnassignUserAsync(Guid workItemId, Guid userId, CancellationToken ct = default)
    {
        var request = new UnassignUserRequest
        {
            WorkItemId = workItemId.ToString(),
            UserId = GetUserId(),
            AssigneeUserId = userId.ToString()
        };
        try
        {
            await _client.Value.UnassignUserAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.UnassignUserAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Work Item Labels ────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<IReadOnlyList<WorkItemDependencyDto>> ListDependenciesAsync(Guid workItemId, CancellationToken ct = default)
    {
        var request = new ListDependenciesRequest { WorkItemId = workItemId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.ListDependenciesAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Dependencies.Select(ToDependencyDto).Where(d => d is not null).Select(d => d!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListDependenciesAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TimeEntryDto>> ListTimeEntriesAsync(Guid workItemId, CancellationToken ct = default)
    {
        var request = new ListTimeEntriesRequest { WorkItemId = workItemId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.ListTimeEntriesAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.TimeEntries.Select(ToTimeEntryDto).Where(t => t is not null).Select(t => t!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListTimeEntriesAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    private static string FormatDateTime(DateTime? dt) =>
        dt?.ToString("O") ?? string.Empty;

    private static DateTime ParseDateTime(string s) =>
        DateTime.TryParse(s, out var dt) ? dt : DateTime.MinValue;

    private static SwimlaneTransitionRuleDto? ToTransitionRuleDto(SwimlaneTransitionRuleMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.Id))
            return null;
        return new SwimlaneTransitionRuleDto
        {
            Id = Guid.Parse(m.Id),
            ProductId = Guid.Parse(m.ProductId),
            FromSwimlaneId = Guid.Parse(m.FromSwimlaneId),
            ToSwimlaneId = Guid.Parse(m.ToSwimlaneId),
            IsAllowed = m.IsAllowed,
            CreatedAt = ParseDateTime(m.CreatedAt)
        };
    }

    private static void PopulateCreateWorkItemRequest(CreateWorkItemDto dto, CreateEpicRequest request)
    {
        request.Title = dto.Title ?? string.Empty;
        request.Description = dto.Description ?? string.Empty;
        request.Priority = dto.Priority.ToString();
        request.StartDate = FormatDateTime(dto.StartDate);
        request.DueDate = FormatDateTime(dto.DueDate);
        request.StoryPoints = dto.StoryPoints ?? 0;
        request.AssigneeIds.AddRange(dto.AssigneeIds.Select(id => id.ToString()));
        request.LabelIds.AddRange(dto.LabelIds.Select(id => id.ToString()));
    }

    private static void PopulateCreateWorkItemRequest(CreateWorkItemDto dto, CreateFeatureRequest request)
    {
        request.Title = dto.Title ?? string.Empty;
        request.Description = dto.Description ?? string.Empty;
        request.Priority = dto.Priority.ToString();
        request.StartDate = FormatDateTime(dto.StartDate);
        request.DueDate = FormatDateTime(dto.DueDate);
        request.StoryPoints = dto.StoryPoints ?? 0;
        request.AssigneeIds.AddRange(dto.AssigneeIds.Select(id => id.ToString()));
        request.LabelIds.AddRange(dto.LabelIds.Select(id => id.ToString()));
    }

    private static void PopulateCreateWorkItemRequest(CreateWorkItemDto dto, CreateItemRequest request)
    {
        request.Title = dto.Title ?? string.Empty;
        request.Description = dto.Description ?? string.Empty;
        request.Priority = dto.Priority.ToString();
        request.StartDate = FormatDateTime(dto.StartDate);
        request.DueDate = FormatDateTime(dto.DueDate);
        request.StoryPoints = dto.StoryPoints ?? 0;
        request.AssigneeIds.AddRange(dto.AssigneeIds.Select(id => id.ToString()));
        request.LabelIds.AddRange(dto.LabelIds.Select(id => id.ToString()));
    }

    private static void PopulateCreateWorkItemRequest(CreateWorkItemDto dto, CreateSubItemRequest request)
    {
        request.Title = dto.Title ?? string.Empty;
        request.Description = dto.Description ?? string.Empty;
        request.Priority = dto.Priority.ToString();
        request.StartDate = FormatDateTime(dto.StartDate);
        request.DueDate = FormatDateTime(dto.DueDate);
        request.StoryPoints = dto.StoryPoints ?? 0;
        request.AssigneeIds.AddRange(dto.AssigneeIds.Select(id => id.ToString()));
        request.LabelIds.AddRange(dto.LabelIds.Select(id => id.ToString()));
    }

    private async Task<WorkItemDto?> CreateWorkItemInternalAsync(
        Func<Task<WorkItemResponse>> call,
        CancellationToken ct,
        string methodName)
    {
        try
        {
            var response = await call();
            return response.Success ? ToWorkItemDto(response.WorkItem) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.{MethodName} failed", methodName);
            throw new InvalidOperationException($"Tracks module operation ({methodName}) failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Deadline / Dispose Helpers ────────────────────────────────────────

    private Metadata DeadlineHeaders(CancellationToken ct)
    {
        var headers = new Metadata();
        if (_options.Timeout > TimeSpan.Zero)
        {
            var deadline = DateTime.UtcNow.Add(_options.Timeout);
            headers.Add("deadline", deadline.ToString("O"));
        }
        return headers;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // The channel belongs to GrpcChannelManager and is shared, so there is nothing to release.
        if (_disposed) return;
        _disposed = true;
    }
}
