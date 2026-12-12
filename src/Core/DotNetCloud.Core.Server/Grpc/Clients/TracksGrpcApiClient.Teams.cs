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
    public async Task<IReadOnlyList<TracksTeamDto>> ListTeamsAsync(CancellationToken ct = default)
    {
        var request = new ListTeamsRequest { UserId = GetUserId() };
        try
        {
            var response = await _client.Value.ListTeamsAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Teams.Select(ToTracksTeamDto).Where(t => t is not null).Select(t => t!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListTeamsAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<TracksTeamDto?> GetTeamAsync(Guid teamId, CancellationToken ct = default)
    {
        var request = new GetTeamRequest { TeamId = teamId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.GetTeamAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToTracksTeamDto(response.Team) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetTeamAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<TracksTeamDto?> CreateTeamAsync(CreateTracksTeamDto dto, CancellationToken ct = default)
    {
        var request = new CreateTeamRequest
        {
            UserId = GetUserId(),
            Name = dto.Name ?? string.Empty,
            Description = dto.Description ?? string.Empty
        };
        try
        {
            var response = await _client.Value.CreateTeamAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToTracksTeamDto(response.Team) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.CreateTeamAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<TracksTeamDto?> UpdateTeamAsync(Guid teamId, UpdateTracksTeamDto dto, CancellationToken ct = default)
    {
        var request = new UpdateTeamRequest
        {
            TeamId = teamId.ToString(),
            UserId = GetUserId(),
            Name = dto.Name ?? string.Empty,
            Description = dto.Description ?? string.Empty
        };
        try
        {
            var response = await _client.Value.UpdateTeamAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToTracksTeamDto(response.Team) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.UpdateTeamAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task DeleteTeamAsync(Guid teamId, CancellationToken ct = default)
    {
        var request = new DeleteTeamRequest { TeamId = teamId.ToString(), UserId = GetUserId() };
        try
        {
            await _client.Value.DeleteTeamAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.DeleteTeamAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TracksTeamMemberDto>> ListTeamMembersAsync(Guid teamId, CancellationToken ct = default)
    {
        var request = new ListTeamMembersRequest { TeamId = teamId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.ListTeamMembersAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Members.Select(ToTracksTeamMemberDto).Where(m => m is not null).Select(m => m!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListTeamMembersAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task AddTeamMemberAsync(Guid teamId, AddTracksTeamMemberDto dto, CancellationToken ct = default)
    {
        var request = new AddTeamMemberRequest
        {
            TeamId = teamId.ToString(),
            UserId = GetUserId(),
            MemberUserId = dto.UserId.ToString(),
            Role = dto.Role.ToString()
        };
        try
        {
            await _client.Value.AddTeamMemberAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.AddTeamMemberAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task RemoveTeamMemberAsync(Guid teamId, Guid userId, CancellationToken ct = default)
    {
        var request = new RemoveTeamMemberRequest
        {
            TeamId = teamId.ToString(),
            UserId = GetUserId(),
            MemberUserId = userId.ToString()
        };
        try
        {
            await _client.Value.RemoveTeamMemberAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.RemoveTeamMemberAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task UpdateTeamMemberRoleAsync(Guid teamId, Guid userId, TracksTeamMemberRole role, CancellationToken ct = default)
    {
        var request = new UpdateTeamMemberRoleRequest
        {
            TeamId = teamId.ToString(),
            UserId = GetUserId(),
            MemberUserId = userId.ToString(),
            Role = role.ToString()
        };
        try
        {
            await _client.Value.UpdateTeamMemberRoleAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.UpdateTeamMemberRoleAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Review Sessions ───────────────────────────────────────────────────

    private static TracksTeamDto? ToTracksTeamDto(TracksTeamMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.Id))
            return null;

        var id = Guid.Parse(m.Id);
        var teamId = !string.IsNullOrEmpty(m.TeamId) ? Guid.Parse(m.TeamId) : (Guid?)null;
        // Only set TeamId if it differs from Id (avoids redundant data)
        return new TracksTeamDto
        {
            Id = id,
            TeamId = teamId != id ? teamId : null,
            Name = m.Name,
            Description = string.IsNullOrEmpty(m.Description) ? null : m.Description,
            MemberCount = m.MemberCount,
            CreatedAt = ParseDateTime(m.CreatedAt)
        };
    }

    private static TracksTeamMemberDto? ToTracksTeamMemberDto(TracksTeamMemberMessage? m)
    {
        if (m is null)
            return null;
        return new TracksTeamMemberDto
        {
            UserId = Guid.Parse(m.UserId),
            DisplayName = m.DisplayName,
            Role = Enum.TryParse<TracksTeamMemberRole>(m.Role, out var role) ? role : TracksTeamMemberRole.Member,
            AssignedAt = ParseDateTime(m.AssignedAt)
        };
    }

}
