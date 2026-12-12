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
    public async Task<IReadOnlyList<CustomViewDto>> ListCustomViewsAsync(Guid productId, CancellationToken ct = default)
    {
        var request = new ListCustomViewsRequest { ProductId = productId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.ListCustomViewsAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Views.Select(ToCustomViewDto).Where(v => v is not null).Select(v => v!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListCustomViewsAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<CustomViewDto?> CreateCustomViewAsync(Guid productId, string name, string filterJson, string sortJson, string? groupBy, string layout, bool isShared, CancellationToken ct = default)
    {
        var request = new CreateCustomViewRequest
        {
            ProductId = productId.ToString(),
            UserId = GetUserId(),
            Name = name ?? string.Empty,
            FilterJson = filterJson ?? string.Empty,
            SortJson = sortJson ?? string.Empty,
            GroupBy = groupBy ?? string.Empty,
            Layout = layout ?? string.Empty,
            IsShared = isShared
        };
        try
        {
            var response = await _client.Value.CreateCustomViewAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToCustomViewDto(response.View) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.CreateCustomViewAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<CustomViewDto?> UpdateCustomViewAsync(Guid productId, Guid viewId, string? name, string? filterJson, string? sortJson, string? groupBy, string? layout, bool? isShared, CancellationToken ct = default)
    {
        var request = new UpdateCustomViewRequest
        {
            ProductId = productId.ToString(),
            ViewId = viewId.ToString(),
            UserId = GetUserId(),
            Name = name ?? string.Empty,
            FilterJson = filterJson ?? string.Empty,
            SortJson = sortJson ?? string.Empty,
            GroupBy = groupBy ?? string.Empty,
            Layout = layout ?? string.Empty,
            IsShared = isShared ?? false
        };
        try
        {
            var response = await _client.Value.UpdateCustomViewAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToCustomViewDto(response.View) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.UpdateCustomViewAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task DeleteCustomViewAsync(Guid productId, Guid viewId, CancellationToken ct = default)
    {
        var request = new DeleteCustomViewRequest
        {
            ProductId = productId.ToString(),
            ViewId = viewId.ToString(),
            UserId = GetUserId()
        };
        try
        {
            await _client.Value.DeleteCustomViewAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.DeleteCustomViewAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Webhooks ──────────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<IReadOnlyList<WebhookSubscriptionDto>> ListProductWebhooksAsync(Guid productId, CancellationToken ct = default)
    {
        var request = new ListProductWebhooksRequest { ProductId = productId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.ListProductWebhooksAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Subscriptions.Select(ToWebhookSubscription).Where(w => w is not null).Select(w => w!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListProductWebhooksAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<WebhookSubscriptionDto?> CreateProductWebhookAsync(Guid productId, string url, List<string> eventTypes, CancellationToken ct = default)
    {
        var request = new CreateProductWebhookRequest
        {
            ProductId = productId.ToString(),
            UserId = GetUserId(),
            Url = url ?? string.Empty
        };
        request.EventTypes.AddRange(eventTypes ?? []);
        try
        {
            var response = await _client.Value.CreateProductWebhookAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToWebhookSubscription(response.Subscription) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.CreateProductWebhookAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<WebhookSubscriptionDto?> UpdateProductWebhookAsync(Guid productId, Guid subscriptionId, string url, List<string> eventTypes, bool isActive, CancellationToken ct = default)
    {
        var request = new UpdateProductWebhookRequest
        {
            ProductId = productId.ToString(),
            SubscriptionId = subscriptionId.ToString(),
            UserId = GetUserId(),
            Url = url ?? string.Empty,
            IsActive = isActive
        };
        request.EventTypes.AddRange(eventTypes ?? []);
        try
        {
            var response = await _client.Value.UpdateProductWebhookAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToWebhookSubscription(response.Subscription) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.UpdateProductWebhookAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task DeleteProductWebhookAsync(Guid productId, Guid subscriptionId, CancellationToken ct = default)
    {
        var request = new DeleteProductWebhookRequest
        {
            ProductId = productId.ToString(),
            SubscriptionId = subscriptionId.ToString(),
            UserId = GetUserId()
        };
        try
        {
            await _client.Value.DeleteProductWebhookAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.DeleteProductWebhookAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<WebhookTestResult> TestProductWebhookAsync(Guid productId, Guid subscriptionId, CancellationToken ct = default)
    {
        var request = new TestProductWebhookRequest
        {
            ProductId = productId.ToString(),
            SubscriptionId = subscriptionId.ToString(),
            UserId = GetUserId()
        };
        try
        {
            var response = await _client.Value.TestProductWebhookAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return new WebhookTestResult(
                response.Success,
                response.DeliverySuccess ? response.StatusCode : null,
                response.DurationMs,
                string.IsNullOrEmpty(response.Error) ? null : response.Error
            );
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.TestProductWebhookAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Roadmap ───────────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<List<AutomationRuleDto>> ListAutomationRulesAsync(Guid productId, CancellationToken ct = default)
    {
        var request = new ListAutomationRulesRequest { ProductId = productId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.ListAutomationRulesAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Rules.Select(ToAutomationRuleDto).Where(r => r is not null).Select(r => r!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListAutomationRulesAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<AutomationRuleDto?> CreateAutomationRuleAsync(Guid productId, CreateAutomationRuleDto dto, CancellationToken ct = default)
    {
        var request = new CreateAutomationRuleRequest
        {
            ProductId = productId.ToString(),
            UserId = GetUserId(),
            Name = dto.Name ?? string.Empty,
            Trigger = dto.Trigger ?? string.Empty,
            ConditionsJson = dto.ConditionsJson ?? string.Empty,
            ActionsJson = dto.ActionsJson ?? string.Empty,
            IsActive = dto.IsActive
        };
        try
        {
            var response = await _client.Value.CreateAutomationRuleAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToAutomationRuleDto(response.Rule) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.CreateAutomationRuleAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<AutomationRuleDto?> UpdateAutomationRuleAsync(Guid ruleId, UpdateAutomationRuleDto dto, CancellationToken ct = default)
    {
        var request = new UpdateAutomationRuleRequest
        {
            RuleId = ruleId.ToString(),
            UserId = GetUserId(),
            Name = dto.Name ?? string.Empty,
            Trigger = dto.Trigger ?? string.Empty,
            ConditionsJson = dto.ConditionsJson ?? string.Empty,
            ActionsJson = dto.ActionsJson ?? string.Empty,
            IsActive = dto.IsActive ?? true
        };
        try
        {
            var response = await _client.Value.UpdateAutomationRuleAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToAutomationRuleDto(response.Rule) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.UpdateAutomationRuleAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task DeleteAutomationRuleAsync(Guid ruleId, CancellationToken ct = default)
    {
        var request = new DeleteAutomationRuleRequest { RuleId = ruleId.ToString(), UserId = GetUserId() };
        try
        {
            await _client.Value.DeleteAutomationRuleAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.DeleteAutomationRuleAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Goals / OKRs ──────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<List<GoalDto>> ListGoalsAsync(Guid productId, CancellationToken ct = default)
    {
        var request = new ListGoalsRequest { ProductId = productId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.ListGoalsAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return !response.Success ? [] : response.Goals.Select(ToGoalDto).Where(g => g is not null).Select(g => g!).ToList();
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.ListGoalsAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<GoalDto?> GetGoalAsync(Guid goalId, CancellationToken ct = default)
    {
        var request = new GetGoalRequest { GoalId = goalId.ToString(), UserId = GetUserId() };
        try
        {
            var response = await _client.Value.GetGoalAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToGoalDto(response.Goal) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.GetGoalAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<GoalDto?> CreateGoalAsync(Guid productId, CreateGoalDto dto, CancellationToken ct = default)
    {
        var request = new CreateGoalRequest
        {
            ProductId = productId.ToString(),
            UserId = GetUserId(),
            Title = dto.Title ?? string.Empty,
            Description = dto.Description ?? string.Empty,
            Type = dto.Type ?? string.Empty,
            ParentGoalId = dto.ParentGoalId?.ToString() ?? string.Empty,
            TargetValue = dto.TargetValue ?? 0,
            ProgressType = dto.ProgressType ?? string.Empty,
            DueDate = FormatDateTime(dto.DueDate)
        };
        try
        {
            var response = await _client.Value.CreateGoalAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToGoalDto(response.Goal) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.CreateGoalAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task<GoalDto?> UpdateGoalAsync(Guid goalId, UpdateGoalDto dto, CancellationToken ct = default)
    {
        var request = new UpdateGoalRequest
        {
            GoalId = goalId.ToString(),
            UserId = GetUserId(),
            Title = dto.Title ?? string.Empty,
            Description = dto.Description ?? string.Empty,
            TargetValue = dto.TargetValue ?? 0,
            CurrentValue = dto.CurrentValue ?? 0,
            ProgressType = dto.ProgressType ?? string.Empty,
            Status = dto.Status ?? string.Empty,
            DueDate = FormatDateTime(dto.DueDate)
        };
        try
        {
            var response = await _client.Value.UpdateGoalAsync(request, DeadlineHeaders(ct)).ResponseAsync;
            return response.Success ? ToGoalDto(response.Goal) : null;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.UpdateGoalAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task DeleteGoalAsync(Guid goalId, CancellationToken ct = default)
    {
        var request = new DeleteGoalRequest { GoalId = goalId.ToString(), UserId = GetUserId() };
        try
        {
            await _client.Value.DeleteGoalAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.DeleteGoalAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task LinkGoalWorkItemAsync(Guid goalId, LinkGoalWorkItemDto dto, CancellationToken ct = default)
    {
        var request = new LinkGoalWorkItemRequest
        {
            GoalId = goalId.ToString(),
            UserId = GetUserId(),
            WorkItemId = dto.WorkItemId.ToString()
        };
        try
        {
            await _client.Value.LinkGoalWorkItemAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.LinkGoalWorkItemAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    /// <inheritdoc />
    public async Task UnlinkGoalWorkItemAsync(Guid goalId, Guid workItemId, CancellationToken ct = default)
    {
        var request = new UnlinkGoalWorkItemRequest
        {
            GoalId = goalId.ToString(),
            UserId = GetUserId(),
            WorkItemId = workItemId.ToString()
        };
        try
        {
            await _client.Value.UnlinkGoalWorkItemAsync(request, DeadlineHeaders(ct)).ResponseAsync;
        }
        catch (RpcException ex)
        {
            _logger.LogError(ex, "TracksGrpcApiClient.UnlinkGoalWorkItemAsync failed");
            throw new InvalidOperationException("Tracks module operation failed: " + ex.Status.Detail, ex);
        }
    }

    // ─── Capacity Planning ─────────────────────────────────────────────────

    private static CustomViewDto? ToCustomViewDto(CustomViewMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.Id))
            return null;
        return new CustomViewDto
        {
            Id = Guid.Parse(m.Id),
            ProductId = Guid.Parse(m.ProductId),
            UserId = Guid.Parse(m.UserId),
            Name = m.Name,
            FilterJson = m.FilterJson,
            SortJson = m.SortJson,
            GroupBy = string.IsNullOrEmpty(m.GroupBy) ? null : m.GroupBy,
            Layout = m.Layout,
            IsShared = m.IsShared,
            CreatedAt = ParseDateTime(m.CreatedAt),
            UpdatedAt = ParseDateTime(m.UpdatedAt)
        };
    }

    private static WebhookSubscriptionDto? ToWebhookSubscription(WebhookSubscriptionMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.Id))
            return null;
        return new WebhookSubscriptionDto
        {
            Id = Guid.Parse(m.Id),
            ProductId = Guid.Parse(m.ProductId),
            Url = m.Url,
            IsActive = m.IsActive,
            CreatedByUserId = Guid.Parse(m.CreatedByUserId),
            EventsJson = m.EventsJson,
            LastDeliveryAt = string.IsNullOrEmpty(m.LastDeliveryAt) ? null : ParseDateTime(m.LastDeliveryAt),
            FailedDeliveryCount = m.FailedDeliveryCount,
            CreatedAt = ParseDateTime(m.CreatedAt),
            UpdatedAt = ParseDateTime(m.UpdatedAt)
        };
    }

    private static AutomationRuleDto? ToAutomationRuleDto(AutomationRuleMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.Id))
            return null;
        return new AutomationRuleDto
        {
            Id = Guid.Parse(m.Id),
            ProductId = Guid.Parse(m.ProductId),
            Name = m.Name,
            Trigger = m.Trigger,
            ConditionsJson = m.ConditionsJson,
            ActionsJson = m.ActionsJson,
            IsActive = m.IsActive,
            CreatedByUserId = Guid.Parse(m.CreatedByUserId),
            LastTriggeredAt = string.IsNullOrEmpty(m.LastTriggeredAt) ? null : ParseDateTime(m.LastTriggeredAt),
            CreatedAt = ParseDateTime(m.CreatedAt),
            UpdatedAt = ParseDateTime(m.UpdatedAt)
        };
    }

    private static GoalDto? ToGoalDto(GoalMessage? m)
    {
        if (m is null || string.IsNullOrEmpty(m.Id))
            return null;
        return new GoalDto
        {
            Id = Guid.Parse(m.Id),
            ProductId = Guid.Parse(m.ProductId),
            Title = m.Title,
            Description = string.IsNullOrEmpty(m.Description) ? null : m.Description,
            Type = m.Type,
            ParentGoalId = string.IsNullOrEmpty(m.ParentGoalId) ? null : Guid.Parse(m.ParentGoalId),
            TargetValue = m.TargetValue,
            CurrentValue = m.CurrentValue,
            ProgressType = m.ProgressType,
            Status = m.Status,
            DueDate = string.IsNullOrEmpty(m.DueDate) ? null : ParseDateTime(m.DueDate),
            CreatedByUserId = Guid.Parse(m.CreatedByUserId),
            LinkedWorkItemCount = m.LinkedWorkItemCount,
            CompletedLinkedWorkItemCount = m.CompletedLinkedWorkItemCount,
            ProgressPercent = m.ProgressPercent,
            CreatedAt = ParseDateTime(m.CreatedAt),
            UpdatedAt = ParseDateTime(m.UpdatedAt)
        };
    }

}
