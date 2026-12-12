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
    public async Task<IReadOnlyList<ProductDto>> ListProductsAsync(Guid organizationId, CancellationToken ct = default)
    {
        var request = new ListProductsRequest
        {
            OrganizationId = organizationId.ToString(),
            UserId = GetUserId(),
            Skip = 0,
            Take = 100,
            IncludeArchived = false
        };
        try
        {
            var response = await _client.Value.ListProductsAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Products.Select(ToProductDto).Where(p => p is not null).Select(p => p!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListProductsAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<ProductDto?> GetProductAsync(Guid productId, CancellationToken ct = default)
    {
        var request = new GetProductRequest { ProductId = productId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.GetProductAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToProductDto(response.Product) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetProductAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<ProductDto?> CreateProductAsync(Guid organizationId, CreateProductDto dto, CancellationToken ct = default)
    {
        var request = new CreateProductRequest
        {
            UserId = GetUserId(),
            OrganizationId = organizationId.ToString(),
            Name = dto.Name ?? string.Empty,
            Description = dto.Description ?? string.Empty,
            Color = dto.Color ?? string.Empty,
            SubItemsEnabled = dto.SubItemsEnabled
        };
        try
        {
            var response = await _client.Value.CreateProductAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToProductDto(response.Product) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.CreateProductAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<ProductDto?> UpdateProductAsync(Guid productId, UpdateProductDto dto, CancellationToken ct = default)
    {
        var request = new UpdateProductRequest
        {
            ProductId = productId.ToString(),
            UserId = GetUserId(),
            Name = dto.Name ?? string.Empty,
            Description = dto.Description ?? string.Empty,
            Color = dto.Color ?? string.Empty,
            SubItemsEnabled = dto.SubItemsEnabled ?? false,
            Etag = dto.ETag ?? string.Empty
        };
        try
        {
            var response = await _client.Value.UpdateProductAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToProductDto(response.Product) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.UpdateProductAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task DeleteProductAsync(Guid productId, CancellationToken ct = default)
    {
        var request = new DeleteProductRequest { ProductId = productId.ToString(), UserId = GetUserId() };
        try
        {
            await _client.Value.DeleteProductAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.DeleteProductAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ProductDto>> ListDeletedProductsAsync(Guid organizationId, CancellationToken ct = default)
    {
        var request = new ListDeletedProductsRequest { OrganizationId = organizationId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.ListDeletedProductsAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Products.Select(ToProductDto).Where(p => p is not null).Select(p => p!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListDeletedProductsAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<ProductDto?> RestoreProductAsync(Guid productId, CancellationToken ct = default)
    {
        var request = new RestoreProductRequest { ProductId = productId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.RestoreProductAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToProductDto(response.Product) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.RestoreProductAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task PermanentDeleteProductAsync(Guid productId, CancellationToken ct = default)
    {
        var request = new PermanentDeleteProductRequest { ProductId = productId.ToString(), UserId = GetUserId() };
        try
        {
            await _client.Value.PermanentDeleteProductAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.PermanentDeleteProductAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Product Members ────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<IReadOnlyList<ProductMemberDto>> ListProductMembersAsync(Guid productId, CancellationToken ct = default)
    {
        var request = new ListProductMembersRequest { ProductId = productId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.ListProductMembersAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Members.Select(ToProductMemberDto).Where(m => m is not null).Select(m => m!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListProductMembersAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task AddProductMemberAsync(Guid productId, AddProductMemberDto dto, CancellationToken ct = default)
    {
        var request = new AddProductMemberRequest
        {
            ProductId = productId.ToString(),
            UserId = GetUserId(),
            MemberUserId = dto.UserId.ToString(),
            Role = dto.Role.ToString()
        };
        try
        {
            await _client.Value.AddProductMemberAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.AddProductMemberAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task RemoveProductMemberAsync(Guid productId, Guid userId, CancellationToken ct = default)
    {
        var request = new RemoveProductMemberRequest
        {
            ProductId = productId.ToString(),
            UserId = GetUserId(),
            MemberUserId = userId.ToString()
        };
        try
        {
            await _client.Value.RemoveProductMemberAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.RemoveProductMemberAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task UpdateProductMemberRoleAsync(Guid productId, Guid userId, ProductMemberRole role, CancellationToken ct = default)
    {
        var request = new UpdateProductMemberRoleRequest
        {
            ProductId = productId.ToString(),
            UserId = GetUserId(),
            MemberUserId = userId.ToString(),
            Role = role.ToString()
        };
        try
        {
            await _client.Value.UpdateProductMemberRoleAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.UpdateProductMemberRoleAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Labels ─────────────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<IReadOnlyList<LabelDto>> ListLabelsAsync(Guid productId, CancellationToken ct = default)
    {
        var request = new ListLabelsRequest { ProductId = productId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.ListLabelsAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Labels.Select(ToLabelDto).Where(l => l is not null).Select(l => l!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListLabelsAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<LabelDto?> CreateLabelAsync(Guid productId, CreateLabelDto dto, CancellationToken ct = default)
    {
        var request = new CreateLabelRequest
        {
            ProductId = productId.ToString(),
            UserId = GetUserId(),
            Title = dto.Title ?? string.Empty,
            Color = dto.Color ?? string.Empty
        };
        try
        {
            var response = await _client.Value.CreateLabelAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToLabelDto(response.Label) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.CreateLabelAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<LabelDto?> UpdateLabelAsync(Guid productId, Guid labelId, UpdateLabelDto dto, CancellationToken ct = default)
    {
        var request = new UpdateLabelRequest
        {
            ProductId = productId.ToString(),
            LabelId = labelId.ToString(),
            UserId = GetUserId(),
            Title = dto.Title ?? string.Empty,
            Color = dto.Color ?? string.Empty
        };
        try
        {
            var response = await _client.Value.UpdateLabelAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToLabelDto(response.Label) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.UpdateLabelAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task DeleteLabelAsync(Guid productId, Guid labelId, CancellationToken ct = default)
    {
        var request = new DeleteLabelRequest
        {
            ProductId = productId.ToString(),
            LabelId = labelId.ToString(),
            UserId = GetUserId()
        };
        try
        {
            await _client.Value.DeleteLabelAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.DeleteLabelAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Swimlanes ──────────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<IReadOnlyList<SwimlaneDto>> ListProductSwimlanesAsync(Guid productId, CancellationToken ct = default)
    {
        var request = new ListProductSwimlanesRequest { ProductId = productId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.ListProductSwimlanesAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Swimlanes.Select(ToSwimlaneDto).Where(s => s is not null).Select(s => s!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListProductSwimlanesAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<SwimlaneDto?> CreateProductSwimlaneAsync(Guid productId, CreateSwimlaneDto dto, CancellationToken ct = default)
    {
        var request = new CreateSwimlaneRequest
        {
            ProductId = productId.ToString(),
            UserId = GetUserId(),
            Title = dto.Title ?? string.Empty,
            Color = dto.Color ?? string.Empty,
            IsDone = dto.IsDone,
            CardLimit = dto.CardLimit ?? 0
        };
        try
        {
            var response = await _client.Value.CreateSwimlaneAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToSwimlaneDto(response.Swimlane) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.CreateProductSwimlaneAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<SwimlaneDto?> UpdateSwimlaneAsync(Guid swimlaneId, UpdateSwimlaneDto dto, CancellationToken ct = default)
    {
        var request = new UpdateSwimlaneRequest
        {
            SwimlaneId = swimlaneId.ToString(),
            UserId = GetUserId(),
            Title = dto.Title ?? string.Empty,
            Color = dto.Color ?? string.Empty,
            IsDone = dto.IsDone ?? false,
            CardLimit = dto.CardLimit ?? 0
        };
        try
        {
            var response = await _client.Value.UpdateSwimlaneAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToSwimlaneDto(response.Swimlane) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.UpdateSwimlaneAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task DeleteSwimlaneAsync(Guid swimlaneId, CancellationToken ct = default)
    {
        var request = new DeleteSwimlaneRequest { SwimlaneId = swimlaneId.ToString(), UserId = GetUserId() };
        try
        {
            await _client.Value.DeleteSwimlaneAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.DeleteSwimlaneAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task ReorderSwimlanesAsync(IReadOnlyList<Guid> swimlaneIds, CancellationToken ct = default)
    {
        var request = new ReorderSwimlanesRequest
        {
            UserId = GetUserId()
        };
        request.OrderedIds.AddRange(swimlaneIds.Select(id => id.ToString()));
        try
        {
            await _client.Value.ReorderSwimlanesAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ReorderSwimlanesAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Swimlane Transition Rules ──────────────────────────────────────────

    /// <inheritdoc />
    public async Task<IReadOnlyList<SwimlaneTransitionRuleDto>> GetSwimlaneTransitionMatrixAsync(Guid productId, CancellationToken ct = default)
    {
        var request = new GetSwimlaneTransitionMatrixRequest { ProductId = productId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.GetSwimlaneTransitionMatrixAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Rules.Select(ToTransitionRuleDto).Where(r => r is not null).Select(r => r!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetSwimlaneTransitionMatrixAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SwimlaneTransitionRuleDto>> SetSwimlaneTransitionMatrixAsync(Guid productId, List<SetTransitionRuleDto> rules, CancellationToken ct = default)
    {
        var request = new SetSwimlaneTransitionMatrixRequest
        {
            ProductId = productId.ToString(),
            UserId = GetUserId()
        };
        request.Rules.AddRange(rules.Select(r => new SetTransitionRuleMessage
        {
            FromSwimlaneId = r.FromSwimlaneId.ToString(),
            ToSwimlaneId = r.ToSwimlaneId.ToString(),
            IsAllowed = r.IsAllowed
        }));
        try
        {
            var response = await _client.Value.SetSwimlaneTransitionMatrixAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Rules.Select(ToTransitionRuleDto).Where(r => r is not null).Select(r => r!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.SetSwimlaneTransitionMatrixAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Work Items ─────────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<IReadOnlyList<UserSearchResult>> SearchUsersAsync(string searchTerm, int maxResults = 8, CancellationToken ct = default)
    {
        var request = new SearchUsersRequest
        {
            SearchTerm = searchTerm ?? string.Empty,
            MaxResults = maxResults,
            UserId = GetUserId()
        };
        try
        {
            var response = await _client.Value.SearchUsersAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Results.Select(r => new UserSearchResult(
                Guid.Parse(r.Id),
                r.DisplayName ?? string.Empty,
                r.Email ?? string.Empty
            )).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.SearchUsersAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Custom Views ──────────────────────────────────────────────────────

    private static ProductDto? ToProductDto(ProductMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.Id))
            return null;
        return new ProductDto
        {
            Id = Guid.Parse(m.Id),
            OrganizationId = Guid.Parse(m.OrganizationId),
            OwnerId = Guid.Parse(m.OwnerId),
            Name = m.Name,
            Description = m.Description,
            Color = m.Color,
            SubItemsEnabled = m.SubItemsEnabled,
            IsArchived = m.IsArchived,
            SwimlaneCount = m.SwimlaneCount,
            EpicCount = m.EpicCount,
            MemberCount = m.MemberCount,
            LabelCount = m.LabelCount,
            ETag = m.Etag,
            CreatedAt = ParseDateTime(m.CreatedAt),
            UpdatedAt = ParseDateTime(m.UpdatedAt),
            DeletedAt = string.IsNullOrEmpty(m.DeletedAt) ? null : ParseDateTime(m.DeletedAt),
            DeletedByUserId = string.IsNullOrEmpty(m.DeletedByUserId) ? null : Guid.Parse(m.DeletedByUserId),
            DeletedByDisplayName = string.IsNullOrEmpty(m.DeletedByDisplayName) ? null : m.DeletedByDisplayName
        };
    }

    private static ProductMemberDto? ToProductMemberDto(ProductMemberMessage? m)
    {
        if (m is null)
            return null;
        return new ProductMemberDto
        {
            UserId = Guid.Parse(m.UserId),
            DisplayName = m.DisplayName,
            Role = Enum.TryParse<ProductMemberRole>(m.Role, out var role) ? role : ProductMemberRole.Viewer,
            JoinedAt = ParseDateTime(m.JoinedAt)
        };
    }

    private static LabelDto? ToLabelDto(LabelMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.Id))
            return null;
        return new LabelDto
        {
            Id = Guid.Parse(m.Id),
            ProductId = Guid.Parse(m.ProductId),
            Title = m.Title,
            Color = m.Color,
            CreatedAt = ParseDateTime(m.CreatedAt)
        };
    }

    private static SwimlaneDto? ToSwimlaneDto(SwimlaneMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.Id))
            return null;
        return new SwimlaneDto
        {
            Id = Guid.Parse(m.Id),
            ContainerType = Enum.TryParse<SwimlaneContainerType>(m.ContainerType, out var ct) ? ct : SwimlaneContainerType.Product,
            ContainerId = Guid.Parse(m.ContainerId),
            Title = m.Title,
            Color = m.Color,
            Position = m.Position,
            CardLimit = m.CardLimit == 0 ? null : m.CardLimit,
            IsDone = m.IsDone,
            IsArchived = m.IsArchived,
            CardCount = m.CardCount,
            CreatedAt = ParseDateTime(m.CreatedAt),
            UpdatedAt = ParseDateTime(m.UpdatedAt)
        };
    }

}
