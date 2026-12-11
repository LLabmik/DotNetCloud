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
    public async Task<ReviewSessionDto?> StartReviewSessionAsync(Guid epicId, CancellationToken ct = default)
    {
        var request = new StartReviewSessionRequest { EpicId = epicId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.StartReviewSessionAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToReviewSessionDto(response.Session) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.StartReviewSessionAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<ReviewSessionDto?> GetReviewSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        var request = new GetReviewSessionRequest { SessionId = sessionId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.GetReviewSessionAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToReviewSessionDto(response.Session) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetReviewSessionAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<ReviewSessionDto?> JoinReviewSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        var request = new JoinReviewSessionRequest { SessionId = sessionId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.JoinReviewSessionAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToReviewSessionDto(response.Session) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.JoinReviewSessionAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task LeaveReviewSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        var request = new LeaveReviewSessionRequest { SessionId = sessionId.ToString(), UserId = GetUserId() };
        try
        {
            await _client.Value.LeaveReviewSessionAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.LeaveReviewSessionAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<ReviewSessionDto?> SetReviewCurrentItemAsync(Guid sessionId, Guid itemId, CancellationToken ct = default)
    {
        var request = new SetReviewCurrentItemRequest
        {
            SessionId = sessionId.ToString(),
            UserId = GetUserId(),
            ItemId = itemId.ToString()
        };
        try
        {
            var response = await _client.Value.SetReviewCurrentItemAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToReviewSessionDto(response.Session) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.SetReviewCurrentItemAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task EndReviewSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        var request = new EndReviewSessionRequest { SessionId = sessionId.ToString(), UserId = GetUserId() };
        try
        {
            await _client.Value.EndReviewSessionAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.EndReviewSessionAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Planning Poker ────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<PokerSessionDto?> StartPokerSessionAsync(Guid epicId, CreatePokerSessionDto dto, CancellationToken ct = default)
    {
        var request = new StartPokerSessionRequest
        {
            EpicId = epicId.ToString(),
            UserId = GetUserId(),
            ItemId = dto.ItemId.ToString(),
            Scale = dto.Scale.ToString(),
            CustomScaleValues = dto.CustomScaleValues ?? string.Empty
        };
        try
        {
            var response = await _client.Value.StartPokerSessionAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToPokerSessionDto(response.Session) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.StartPokerSessionAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<PokerSessionDto?> GetPokerSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        var request = new GetPokerSessionRequest { SessionId = sessionId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.GetPokerSessionAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToPokerSessionDto(response.Session) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetPokerSessionAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<PokerSessionDto?> GetActivePokerSessionByReviewSessionAsync(Guid reviewSessionId, CancellationToken ct = default)
    {
        var request = new GetActivePokerSessionByReviewSessionRequest
        {
            ReviewSessionId = reviewSessionId.ToString(),
            UserId = GetUserId()
        };
        try
        {
            var response = await _client.Value.GetActivePokerSessionByReviewSessionAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToPokerSessionDto(response.Session) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetActivePokerSessionByReviewSessionAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<PokerSessionDto?> SubmitPokerVoteAsync(Guid sessionId, SubmitPokerVoteDto dto, CancellationToken ct = default)
    {
        var request = new SubmitPokerVoteRequest
        {
            SessionId = sessionId.ToString(),
            UserId = GetUserId(),
            Estimate = dto.Estimate ?? string.Empty
        };
        try
        {
            var response = await _client.Value.SubmitPokerVoteAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToPokerSessionDto(response.Session) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.SubmitPokerVoteAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<PokerSessionDto?> RevealPokerSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        var request = new RevealPokerSessionRequest { SessionId = sessionId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.RevealPokerSessionAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToPokerSessionDto(response.Session) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.RevealPokerSessionAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<PokerSessionDto?> AcceptPokerEstimateAsync(Guid sessionId, string estimate, CancellationToken ct = default)
    {
        var request = new AcceptPokerEstimateRequest
        {
            SessionId = sessionId.ToString(),
            UserId = GetUserId(),
            AcceptedEstimate = estimate ?? string.Empty
        };
        try
        {
            var response = await _client.Value.AcceptPokerEstimateAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToPokerSessionDto(response.Session) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.AcceptPokerEstimateAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PokerVoteStatusDto>> GetPokerVoteStatusAsync(Guid sessionId, CancellationToken ct = default)
    {
        var request = new GetPokerVoteStatusRequest { SessionId = sessionId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.GetPokerVoteStatusAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Statuses.Select(s => new PokerVoteStatusDto
            {
                HasVoted = s.HasVoted,
                Estimate = s.Estimate
            }).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetPokerVoteStatusAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── User Search ────────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<IReadOnlyList<SprintDiscussionDto>> ListReviewDiscussionsAsync(Guid reviewSessionId, int skip = 0, int take = 50, CancellationToken ct = default)
    {
        var request = new ListReviewDiscussionsRequest { ReviewSessionId = reviewSessionId.ToString(), Skip = skip, Take = take };
        try
        {
            var response = await _client.Value.ListReviewDiscussionsAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Messages.Select(ToSprintDiscussionDto).Where(d => d is not null).Select(d => d!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListReviewDiscussionsAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<SprintDiscussionDto?> SendReviewDiscussionAsync(Guid reviewSessionId, string content, CancellationToken ct = default)
    {
        var request = new SendReviewDiscussionRequest { ReviewSessionId = reviewSessionId.ToString(), UserId = GetUserId(), Content = content };
        try
        {
            var response = await _client.Value.SendReviewDiscussionAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return ToSprintDiscussionDto(response);
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.SendReviewDiscussionAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Proto-to-DTO Mapping Helpers ──────────────────────────────────────

    private static PokerSessionDto? ToPokerSessionDto(PokerSessionMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.Id))
            return null;
        return new PokerSessionDto
        {
            Id = Guid.Parse(m.Id),
            EpicId = Guid.Parse(m.EpicId),
            ItemId = Guid.Parse(m.ItemId),
            CreatedByUserId = Guid.Parse(m.CreatedByUserId),
            Scale = Enum.TryParse<PokerScale>(m.Scale, out var scale) ? scale : PokerScale.Fibonacci,
            CustomScaleValues = string.IsNullOrEmpty(m.CustomScaleValues) ? null : m.CustomScaleValues,
            Status = Enum.TryParse<PokerSessionStatus>(m.Status, out var status) ? status : PokerSessionStatus.Voting,
            AcceptedEstimate = string.IsNullOrEmpty(m.AcceptedEstimate) ? null : m.AcceptedEstimate,
            Round = m.Round,
            ReviewSessionId = string.IsNullOrEmpty(m.ReviewSessionId) ? null : Guid.Parse(m.ReviewSessionId),
            CreatedAt = ParseDateTime(m.CreatedAt),
            UpdatedAt = ParseDateTime(m.UpdatedAt)
        };
    }

    private static ReviewSessionDto? ToReviewSessionDto(ReviewSessionMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.Id))
            return null;
        return new ReviewSessionDto
        {
            Id = Guid.Parse(m.Id),
            EpicId = Guid.Parse(m.EpicId),
            HostUserId = Guid.Parse(m.HostUserId),
            CurrentItemId = string.IsNullOrEmpty(m.CurrentItemId) ? null : Guid.Parse(m.CurrentItemId),
            Status = Enum.TryParse<ReviewSessionStatus>(m.Status, out var status) ? status : ReviewSessionStatus.Active,
            ParticipantCount = m.ParticipantCount,
            CreatedAt = ParseDateTime(m.CreatedAt),
            EndedAt = string.IsNullOrEmpty(m.EndedAt) ? null : ParseDateTime(m.EndedAt)
        };
    }

}
