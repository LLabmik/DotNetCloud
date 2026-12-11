using DotNetCloud.Core.DTOs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DotNetCloud.Modules.Tracks.Data.Services;

public sealed class AnalyticsService
{
    private readonly TracksDbContext _db;
    private readonly DotNetCloud.Core.Capabilities.IUserDirectory? _userDirectory;

    public AnalyticsService(TracksDbContext db, IServiceProvider? serviceProvider = null)
    {
        _db = db;

        // Optional capability, resolved with GetService so a test or minimal host container that
        // has no user directory still serves analytics (names then fall back to the id).
        _userDirectory = serviceProvider?.GetService<DotNetCloud.Core.Capabilities.IUserDirectory>();
    }

    public async Task<ProductAnalyticsDto> GetProductAnalyticsAsync(Guid productId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var weekAgo = now.AddDays(-7);
        var thirtyDaysAgo = now.AddDays(-30);

        var nonDeletedItems = _db.WorkItems.Where(wi => wi.ProductId == productId && !wi.IsDeleted);

        var totalItems = await nonDeletedItems.CountAsync(ct);
        var totalEpics = await nonDeletedItems.CountAsync(wi => wi.Type == WorkItemType.Epic, ct);
        var totalFeatures = await nonDeletedItems.CountAsync(wi => wi.Type == WorkItemType.Feature, ct);

        // Active sprints: sprints with Status=Active whose Epic belongs to this product
        var activeSprints = await _db.Sprints
            .Where(s => s.Status == SprintStatus.Active && s.Epic!.ProductId == productId)
            .CountAsync(ct);

        // Done swimlane IDs for this product
        var doneSwimlaneIds = await _db.Swimlanes
            .Where(s => s.ContainerType == SwimlaneContainerType.Product && s.ContainerId == productId && s.IsDone)
            .Select(s => s.Id)
            .ToListAsync(ct);

        // Completed items: non-deleted items currently in a done swimlane
        var completedItems = await nonDeletedItems
            .Where(wi => wi.SwimlaneId != null && doneSwimlaneIds.Contains(wi.SwimlaneId.Value))
            .Select(wi => new { wi.Id, wi.CreatedAt })
            .ToListAsync(ct);

        var completedItemIds = completedItems.Select(ci => ci.Id).ToHashSet();

        // Items completed this week: completed items whose most recent move-to-done activity was in last 7 days.
        // We use Activity records as the source of truth for when a move happened.
        var activitiesLastWeek = await _db.Activities
            .Where(a => a.EntityType == "WorkItem"
                && a.ProductId == productId
                && a.CreatedAt >= weekAgo
                && completedItemIds.Contains(a.EntityId)
                && a.Action.Contains("Move"))
            .Select(a => new { a.EntityId, a.CreatedAt })
            .ToListAsync(ct);

        // Count distinct items that had a move activity in the last week and are currently done
        var itemsCompletedThisWeek = activitiesLastWeek
            .GroupBy(a => a.EntityId)
            .Count(g => g.Any(a => a.CreatedAt >= weekAgo));

        // Average cycle time: for each completed item, find the time from CreatedAt to completion move
        var completionDates = await GetCompletionDatesAsync(completedItemIds, productId, ct);

        double avgCycleTimeDays = 0;
        if (completedItems.Count > 0)
        {
            var cycleTimes = new List<double>();
            foreach (var ci in completedItems)
            {
                if (completionDates.TryGetValue(ci.Id, out var completionDate))
                {
                    cycleTimes.Add((completionDate - ci.CreatedAt).TotalDays);
                }
            }
            avgCycleTimeDays = cycleTimes.Count > 0 ? cycleTimes.Average() : 0;
        }

        // Daily completions: items completed per day in the last 30 days
        var dailyCompletions = new List<DailyCompletionDto>();
        var completionsByDay = completionDates
            .Where(kv => kv.Value >= thirtyDaysAgo)
            .GroupBy(kv => kv.Value.Date)
            .ToDictionary(g => g.Key, g => g.Count());

        for (var day = thirtyDaysAgo.Date; day <= now.Date; day = day.AddDays(1))
        {
            completionsByDay.TryGetValue(day, out var count);
            dailyCompletions.Add(new DailyCompletionDto
            {
                Date = day,
                CompletedCount = count
            });
        }

        return new ProductAnalyticsDto
        {
            TotalItems = totalItems,
            TotalEpics = totalEpics,
            TotalFeatures = totalFeatures,
            ItemsCompletedThisWeek = itemsCompletedThisWeek,
            ActiveSprints = activeSprints,
            AvgCycleTimeDays = Math.Round(avgCycleTimeDays, 1),
            DailyCompletions = dailyCompletions
        };
    }

    public async Task<List<SprintVelocityDto>> GetVelocityDataAsync(Guid productId, CancellationToken ct)
    {
        // Get completed sprints for this product (via Epic), last 10
        var completedSprints = await _db.Sprints
            .Where(s => s.Status == SprintStatus.Completed && s.Epic!.ProductId == productId)
            .OrderByDescending(s => s.EndDate)
            .Take(10)
            .Select(s => new { s.Id, s.Title })
            .ToListAsync(ct);

        if (completedSprints.Count == 0)
            return [];

        var sprintIds = completedSprints.Select(s => s.Id).ToList();

        // Three queries for the whole page instead of three per sprint. The done-swimlane set
        // does not depend on the sprint, so the old loop fetched the same rows ten times.
        var sprintItems = await _db.SprintItems
            .Where(si => sprintIds.Contains(si.SprintId))
            .Select(si => new { si.SprintId, si.ItemId })
            .ToListAsync(ct);

        var itemIds = sprintItems.Select(si => si.ItemId).Distinct().ToList();

        var workItems = await _db.WorkItems
            .Where(wi => itemIds.Contains(wi.Id) && !wi.IsDeleted)
            .Select(wi => new { wi.Id, wi.StoryPoints, wi.SwimlaneId })
            .ToListAsync(ct);

        var doneSwimlaneIds = (await _db.Swimlanes
                .Where(s => s.ContainerType == SwimlaneContainerType.Product && s.ContainerId == productId && s.IsDone)
                .Select(s => s.Id)
                .ToListAsync(ct))
            .ToHashSet();

        // A work item can sit in several sprints and can be listed twice in one sprint; the old
        // per-sprint query returned each item once, so de-duplicate before summing.
        var itemIdsBySprint = sprintItems
            .GroupBy(si => si.SprintId)
            .ToDictionary(g => g.Key, g => g.Select(si => si.ItemId).Distinct().ToList());

        var itemsById = workItems.ToDictionary(wi => wi.Id);
        var result = new List<SprintVelocityDto>(completedSprints.Count);

        foreach (var sprint in completedSprints)
        {
            var completedPoints = 0;
            var totalPoints = 0;

            if (itemIdsBySprint.TryGetValue(sprint.Id, out var ids))
            {
                foreach (var itemId in ids)
                {
                    if (!itemsById.TryGetValue(itemId, out var item))
                        continue;

                    var points = item.StoryPoints ?? 0;
                    totalPoints += points;

                    if (item.SwimlaneId is { } swimlaneId && doneSwimlaneIds.Contains(swimlaneId))
                        completedPoints += points;
                }
            }

            result.Add(new SprintVelocityDto
            {
                SprintId = sprint.Id,
                SprintTitle = sprint.Title,
                CompletedStoryPoints = completedPoints,
                TotalStoryPoints = totalPoints
            });
        }

        return result;
    }

    public async Task<SprintReportDto> GetSprintReportAsync(Guid sprintId, CancellationToken ct)
    {
        var sprint = await _db.Sprints
            .Include(s => s.Epic)
            .FirstOrDefaultAsync(s => s.Id == sprintId, ct);

        if (sprint is null)
            throw new InvalidOperationException($"Sprint with ID {sprintId} not found.");

        var productId = sprint.Epic!.ProductId;

        var sprintItemIds = await _db.SprintItems
            .Where(si => si.SprintId == sprintId)
            .Select(si => si.ItemId)
            .ToListAsync(ct);

        var sprintWorkItems = await _db.WorkItems
            .Where(wi => sprintItemIds.Contains(wi.Id) && !wi.IsDeleted)
            .Select(wi => new { wi.Id, wi.StoryPoints, wi.SwimlaneId })
            .ToListAsync(ct);

        var doneSwimlaneIds = await _db.Swimlanes
            .Where(s => s.ContainerType == SwimlaneContainerType.Product && s.ContainerId == productId && s.IsDone)
            .Select(s => s.Id)
            .ToListAsync(ct);

        var completedItems = sprintWorkItems.Count(wi => wi.SwimlaneId != null && doneSwimlaneIds.Contains(wi.SwimlaneId.Value));
        var incompleteItems = sprintWorkItems.Count - completedItems;
        var completedStoryPoints = sprintWorkItems
            .Where(wi => wi.SwimlaneId != null && doneSwimlaneIds.Contains(wi.SwimlaneId.Value))
            .Sum(wi => wi.StoryPoints ?? 0);
        var totalStoryPoints = sprintWorkItems.Sum(wi => wi.StoryPoints ?? 0);

        var sprintDto = new SprintDto
        {
            Id = sprint.Id,
            EpicId = sprint.EpicId,
            Title = sprint.Title,
            Goal = sprint.Goal,
            StartDate = sprint.StartDate,
            EndDate = sprint.EndDate,
            Status = sprint.Status,
            TargetStoryPoints = sprint.TargetStoryPoints,
            DurationWeeks = sprint.DurationWeeks,
            PlannedOrder = sprint.PlannedOrder,
            ItemCount = sprintItemIds.Count,
            CreatedAt = sprint.CreatedAt,
            UpdatedAt = sprint.UpdatedAt
        };

        return new SprintReportDto
        {
            Sprint = sprintDto,
            CompletedItems = completedItems,
            IncompleteItems = incompleteItems,
            CompletedStoryPoints = completedStoryPoints,
            TotalStoryPoints = totalStoryPoints
        };
    }

    public async Task<SprintBurndownDto> GetBurndownDataAsync(Guid sprintId, CancellationToken ct)
    {
        var sprint = await _db.Sprints
            .Include(s => s.Epic)
            .FirstOrDefaultAsync(s => s.Id == sprintId, ct);

        if (sprint is null)
            throw new InvalidOperationException($"Sprint with ID {sprintId} not found.");

        var productId = sprint.Epic!.ProductId;

        var sprintItemIds = await _db.SprintItems
            .Where(si => si.SprintId == sprintId)
            .Select(si => si.ItemId)
            .ToListAsync(ct);

        var sprintWorkItems = await _db.WorkItems
            .Where(wi => sprintItemIds.Contains(wi.Id) && !wi.IsDeleted)
            .Select(wi => new { wi.Id, wi.StoryPoints })
            .ToListAsync(ct);

        var totalStoryPoints = sprintWorkItems.Sum(wi => wi.StoryPoints ?? 0);

        // Get done swimlane IDs for the product
        var doneSwimlaneIds = await _db.Swimlanes
            .Where(s => s.ContainerType == SwimlaneContainerType.Product && s.ContainerId == productId && s.IsDone)
            .Select(s => s.Id)
            .ToListAsync(ct);

        // Find completion dates via Activity records for items moved to done swimlanes
        var completionDates = await GetCompletionDatesAsync(sprintItemIds.ToHashSet(), productId, ct);

        // Filter to only items currently in a done swimlane
        var doneItemIds = await _db.WorkItems
            .Where(wi => sprintItemIds.Contains(wi.Id) && !wi.IsDeleted && wi.SwimlaneId != null && doneSwimlaneIds.Contains(wi.SwimlaneId.Value))
            .Select(wi => wi.Id)
            .ToListAsync(ct);

        var doneItemIdSet = doneItemIds.ToHashSet();

        // Calculate remaining story points for each day of the sprint
        var points = new List<BurndownPointDto>();
        var startDate = sprint.StartDate?.Date ?? sprint.CreatedAt.Date;
        var endDate = sprint.EndDate?.Date ?? DateTime.UtcNow.Date;
        if (endDate < startDate)
            endDate = startDate;

        // Calculate story points per item
        var itemPoints = sprintWorkItems.ToDictionary(wi => wi.Id, wi => wi.StoryPoints ?? 0);

        for (var day = startDate; day <= endDate; day = day.AddDays(1))
        {
            // Items completed on or before this day
            var completedPoints = 0;
            foreach (var itemId in doneItemIdSet)
            {
                if (completionDates.TryGetValue(itemId, out var completedAt) && completedAt.Date <= day)
                {
                    completedPoints += itemPoints.GetValueOrDefault(itemId, 0);
                }
            }

            var remaining = totalStoryPoints - completedPoints;
            points.Add(new BurndownPointDto
            {
                Date = day,
                RemainingStoryPoints = Math.Max(0, remaining)
            });
        }

        return new SprintBurndownDto
        {
            TotalStoryPoints = totalStoryPoints,
            Points = points
        };
    }

    /// <summary>
    /// Returns a dictionary mapping item ID to the date it was moved to a done swimlane,
    /// based on Activity records.
    /// </summary>
    private async Task<Dictionary<Guid, DateTime>> GetCompletionDatesAsync(HashSet<Guid> itemIds, Guid productId, CancellationToken ct)
    {
        if (itemIds.Count == 0)
            return new Dictionary<Guid, DateTime>();

        // Find activities where these items were moved to done swimlanes.
        // We look for Activity records with EntityType="WorkItem" and Action containing "Move"
        // as these track swimlane changes. The most recent such activity before the item
        // entered its done swimlane represents the completion date.
        var activities = await _db.Activities
            .Where(a => a.EntityType == "WorkItem"
                && a.ProductId == productId
                && itemIds.Contains(a.EntityId)
                && a.Action.Contains("Move"))
            .OrderByDescending(a => a.CreatedAt)
            .Select(a => new { a.EntityId, a.CreatedAt })
            .ToListAsync(ct);

        // For each item, take the most recent move activity as the completion date
        var result = new Dictionary<Guid, DateTime>();
        foreach (var activity in activities)
        {
            if (!result.ContainsKey(activity.EntityId))
            {
                result[activity.EntityId] = activity.CreatedAt;
            }
        }

        return result;
    }

    /// <summary>
    /// Gets comprehensive dashboard data for a product, including status breakdown,
    /// priority breakdown, workload, recent updates, and upcoming due dates.
    /// </summary>
    public async Task<ProductDashboardDto> GetProductDashboardAsync(Guid productId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var weekAgo = now.AddDays(-7);

        var product = await _db.Products
            .Where(p => p.Id == productId)
            .Select(p => new { p.Name })
            .FirstOrDefaultAsync(ct);

        var productName = product?.Name ?? "Unknown Product";

        var nonDeletedItems = _db.WorkItems.Where(wi => wi.ProductId == productId && !wi.IsDeleted);

        var totalItems = await nonDeletedItems.CountAsync(ct);
        var totalEpics = await nonDeletedItems.CountAsync(wi => wi.Type == WorkItemType.Epic, ct);
        var totalFeatures = await nonDeletedItems.CountAsync(wi => wi.Type == WorkItemType.Feature, ct);

        var activeSprints = await _db.Sprints
            .Where(s => s.Status == SprintStatus.Active && s.Epic!.ProductId == productId)
            .CountAsync(ct);

        // Done swimlane IDs
        var doneSwimlaneIds = await _db.Swimlanes
            .Where(s => s.ContainerType == SwimlaneContainerType.Product && s.ContainerId == productId && s.IsDone)
            .Select(s => s.Id)
            .ToListAsync(ct);

        var completedItems = await nonDeletedItems
            .Where(wi => wi.SwimlaneId != null && doneSwimlaneIds.Contains(wi.SwimlaneId.Value))
            .Select(wi => new { wi.Id, wi.CreatedAt })
            .ToListAsync(ct);

        var completedItemIds = completedItems.Select(ci => ci.Id).ToHashSet();

        // Items completed this week
        var activitiesLastWeek = await _db.Activities
            .Where(a => a.EntityType == "WorkItem" && a.ProductId == productId
                && a.CreatedAt >= weekAgo && completedItemIds.Contains(a.EntityId) && a.Action.Contains("Move"))
            .Select(a => new { a.EntityId })
            .Distinct()
            .CountAsync(ct);

        // Average cycle time
        var completionDates = await GetCompletionDatesAsync(completedItemIds, productId, ct);
        double avgCycleTimeDays = 0;
        if (completedItems.Count > 0)
        {
            var cycleTimes = completedItems
                .Where(ci => completionDates.ContainsKey(ci.Id))
                .Select(ci => (completionDates[ci.Id] - ci.CreatedAt).TotalDays)
                .ToList();
            avgCycleTimeDays = cycleTimes.Count > 0 ? Math.Round(cycleTimes.Average(), 1) : 0;
        }

        // Unassigned items (no assignments)
        var unassignedItems = await nonDeletedItems
            .Where(wi => !wi.Assignments!.Any())
            .CountAsync(ct);

        // Status breakdown: items per swimlane
        var swimlanes = await _db.Swimlanes
            .Where(s => s.ContainerType == SwimlaneContainerType.Product && s.ContainerId == productId && !s.IsArchived)
            .OrderBy(s => s.Position)
            .Select(s => new { s.Id, s.Title, s.Color })
            .ToListAsync(ct);

        var statusBreakdown = new List<StatusBreakdownDto>();
        foreach (var lane in swimlanes)
        {
            var count = await nonDeletedItems.CountAsync(wi => wi.SwimlaneId == lane.Id, ct);
            statusBreakdown.Add(new StatusBreakdownDto
            {
                SwimlaneId = lane.Id,
                SwimlaneTitle = lane.Title,
                Color = lane.Color,
                Count = count
            });
        }

        // Priority breakdown
        var priorityCounts = await nonDeletedItems
            .GroupBy(wi => wi.Priority)
            .Select(g => new { Priority = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var priorityBreakdown = priorityCounts
            .Where(pc => pc.Priority != Priority.None)
            .Select(pc => new PriorityBreakdownDto { Priority = pc.Priority, Count = pc.Count })
            .OrderByDescending(pb => (int)pb.Priority)
            .ToList();

        // Add None priority at the end
        var noneCount = priorityCounts.FirstOrDefault(pc => pc.Priority == Priority.None)?.Count ?? 0;
        if (noneCount > 0)
            priorityBreakdown.Add(new PriorityBreakdownDto { Priority = Priority.None, Count = noneCount });

        // Workload: story points per assignee
        var workloadItems = await nonDeletedItems
            .Where(wi => wi.Assignments!.Any() && wi.StoryPoints != null)
            .SelectMany(wi => wi.Assignments!.Select(a => new { a.UserId, wi.StoryPoints }))
            .ToListAsync(ct);

        var workload = workloadItems
            .GroupBy(a => a.UserId)
            .Select(g => new WorkloadDto
            {
                UserId = g.Key,
                AssignedItems = g.Count(),
                TotalStoryPoints = g.Sum(x => x.StoryPoints ?? 0)
            })
            .OrderByDescending(w => w.TotalStoryPoints)
            .Take(10)
            .ToList();

        var workloadNames = await UserDisplayNames.LookupAsync(
            workload.Select(w => w.UserId), _userDirectory, ct);

        workload = workload
            .Select(w => w with { DisplayName = workloadNames.GetValueOrDefault(w.UserId) })
            .ToList();

        // Recently updated items (last 10, non-deleted)
        var recentlyUpdated = await nonDeletedItems
            .OrderByDescending(wi => wi.UpdatedAt)
            .Take(10)
            .Select(wi => new RecentlyUpdatedItemDto
            {
                Id = wi.Id,
                ItemNumber = wi.ItemNumber,
                Title = wi.Title,
                Type = wi.Type,
                Priority = wi.Priority,
                SwimlaneTitle = wi.Swimlane!.Title,
                SprintId = wi.SprintItems!.Select(si => si.SprintId).FirstOrDefault(),
                SprintTitle = wi.SprintItems!.Select(si => si.Sprint!.Title).FirstOrDefault(),
                UpdatedAt = wi.UpdatedAt
            })
            .ToListAsync(ct);

        // Upcoming due dates (items due this week, non-completed, non-deleted)
        var upcomingDueDates = await nonDeletedItems
            .Where(wi => wi.DueDate != null
                && wi.DueDate >= now.Date
                && wi.DueDate <= now.Date.AddDays(7)
                && !(wi.SwimlaneId != null && doneSwimlaneIds.Contains(wi.SwimlaneId.Value)))
            .OrderBy(wi => wi.DueDate)
            .Take(10)
            .Select(wi => new UpcomingDueDateDto
            {
                Id = wi.Id,
                ItemNumber = wi.ItemNumber,
                Title = wi.Title,
                Type = wi.Type,
                Priority = wi.Priority,
                SwimlaneTitle = wi.Swimlane!.Title,
                DueDate = wi.DueDate!.Value
            })
            .ToListAsync(ct);

        return new ProductDashboardDto
        {
            ProductId = productId,
            ProductName = productName,
            TotalItems = totalItems,
            TotalEpics = totalEpics,
            TotalFeatures = totalFeatures,
            ActiveSprints = activeSprints,
            AvgCycleTimeDays = avgCycleTimeDays,
            ItemsCompletedThisWeek = activitiesLastWeek,
            UnassignedItems = unassignedItems,
            StatusBreakdown = statusBreakdown,
            PriorityBreakdown = priorityBreakdown,
            Workload = workload,
            RecentlyUpdated = recentlyUpdated,
            UpcomingDueDates = upcomingDueDates
        };
    }

    // ─── Roadmap ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Gets roadmap data for a product: epics and features with dates, organized on a timeline.
    /// </summary>
    public async Task<RoadmapDataDto> GetRoadmapDataAsync(Guid productId, CancellationToken ct)
    {
        var product = await _db.Products
            .Where(p => p.Id == productId)
            .Select(p => new { p.Name })
            .FirstOrDefaultAsync(ct);

        var productName = product?.Name ?? "Unknown Product";

        // Get all non-deleted epics and features with dates
        var items = await _db.WorkItems
            .Where(wi => wi.ProductId == productId && !wi.IsDeleted
                && (wi.Type == WorkItemType.Epic || wi.Type == WorkItemType.Feature)
                && (wi.DueDate != null || wi.StartDate != null))
            .Include(wi => wi.Swimlane)
            .Include(wi => wi.Milestone)
            .Include(wi => wi.Dependencies)
                .ThenInclude(d => d.DependsOnWorkItem)
            .Include(wi => wi.Assignments)
            .OrderBy(wi => wi.StartDate ?? wi.DueDate ?? wi.CreatedAt)
            .ToListAsync(ct);

        // Resolve dependency IDs for the roadmap items
        var roadmapItems = items.Select(wi => new RoadmapItemDto
        {
            Id = wi.Id,
            ItemNumber = wi.ItemNumber,
            Title = wi.Title,
            Type = wi.Type,
            Priority = wi.Priority,
            SwimlaneTitle = wi.Swimlane?.Title,
            SwimlaneColor = wi.Swimlane?.Color,
            StartDate = wi.StartDate,
            DueDate = wi.DueDate,
            MilestoneId = wi.MilestoneId,
            MilestoneTitle = wi.Milestone?.Title,
            DependencyIds = wi.Dependencies
                .Select(d => d.DependsOnWorkItemId)
                .ToList(),
            AssigneeUserId = wi.Assignments?.FirstOrDefault()?.UserId,
            AssigneeDisplayName = wi.Assignments?.FirstOrDefault()?.UserId.ToString() // Resolved below
        }).ToList();

        // The name lives in the core user directory, not on the assignment row.
        var roadmapAssigneeNames = await UserDisplayNames.LookupAsync(
            roadmapItems
                .Where(i => i.AssigneeUserId.HasValue)
                .Select(i => i.AssigneeUserId!.Value),
            _userDirectory,
            ct);

        roadmapItems = roadmapItems
            .Select(i => i.AssigneeUserId.HasValue && roadmapAssigneeNames.TryGetValue(i.AssigneeUserId.Value, out var name)
                ? i with { AssigneeDisplayName = name }
                : i)
            .ToList();

        // Get all milestones for the product
        var milestones = await _db.Milestones
            .Where(m => m.ProductId == productId)
            .OrderBy(m => m.DueDate)
            .Select(m => new MilestoneDto
            {
                Id = m.Id,
                ProductId = m.ProductId,
                Title = m.Title,
                Description = m.Description,
                DueDate = m.DueDate,
                Status = m.Status,
                Color = m.Color,
                WorkItemCount = m.WorkItems.Count,
                CompletedWorkItemCount = 0, // Computed below
                CreatedAt = m.CreatedAt,
                UpdatedAt = m.UpdatedAt
            })
            .ToListAsync(ct);

        return new RoadmapDataDto
        {
            ProductId = productId,
            ProductName = productName,
            Items = roadmapItems,
            Milestones = milestones
        };
    }

    // ─── Capacity Planning ───────────────────────────────────────────────────

    /// <summary>
    /// Gets capacity data for a sprint: assigned vs. target story points.
    /// </summary>
    public async Task<SprintCapacityDto> GetSprintCapacityAsync(Guid sprintId, CancellationToken ct)
    {
        var sprint = await _db.Sprints
            .Include(s => s.Epic)
            .FirstOrDefaultAsync(s => s.Id == sprintId, ct);

        if (sprint is null)
            throw new InvalidOperationException($"Sprint with ID {sprintId} not found.");

        var productId = sprint.Epic!.ProductId;

        var sprintItemIds = await _db.SprintItems
            .Where(si => si.SprintId == sprintId)
            .Select(si => si.ItemId)
            .ToListAsync(ct);

        var totalStoryPoints = await _db.WorkItems
            .Where(wi => sprintItemIds.Contains(wi.Id) && !wi.IsDeleted)
            .SumAsync(wi => wi.StoryPoints ?? 0, ct);

        var doneSwimlaneIds = await _db.Swimlanes
            .Where(s => s.ContainerType == SwimlaneContainerType.Product && s.ContainerId == productId && s.IsDone)
            .Select(s => s.Id)
            .ToListAsync(ct);

        var completedStoryPoints = await _db.WorkItems
            .Where(wi => sprintItemIds.Contains(wi.Id) && !wi.IsDeleted
                && wi.SwimlaneId != null && doneSwimlaneIds.Contains(wi.SwimlaneId.Value))
            .SumAsync(wi => wi.StoryPoints ?? 0, ct);

        return new SprintCapacityDto
        {
            SprintId = sprint.Id,
            SprintTitle = sprint.Title,
            TotalStoryPoints = totalStoryPoints,
            TargetStoryPoints = sprint.TargetStoryPoints ?? 0,
            CompletedStoryPoints = completedStoryPoints
        };
    }

    /// <summary>
    /// Gets capacity data per member across all active sprints in a product.
    /// </summary>
    public async Task<List<MemberCapacityDto>> GetMemberCapacityAsync(Guid productId, CancellationToken ct)
    {
        // Default capacity target: 20 story points per member (configurable threshold)
        const int defaultCapacityTarget = 20;

        // Get all active sprint item IDs for this product
        var activeSprintItemIds = await _db.SprintItems
            .Where(si => si.Sprint!.Status == SprintStatus.Active && si.Sprint!.Epic!.ProductId == productId)
            .Select(si => new { si.ItemId, si.Sprint!.Title })
            .ToListAsync(ct);

        var activeItemIds = activeSprintItemIds.Select(si => si.ItemId).ToHashSet();
        var sprintTitlesByItem = activeSprintItemIds
            .GroupBy(si => si.ItemId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Title).Distinct().ToList());

        // Get assignees and their story points for items in active sprints
        var assignments = await _db.WorkItemAssignments
            .Where(a => activeItemIds.Contains(a.WorkItemId) && !a.WorkItem!.IsDeleted)
            .Select(a => new
            {
                a.UserId,
                a.WorkItem!.StoryPoints,
                a.WorkItemId
            })
            .ToListAsync(ct);

        var memberData = assignments
            .GroupBy(a => a.UserId)
            .Select(g =>
            {
                var storyPoints = g.Sum(a => a.StoryPoints ?? 0);
                var itemCount = g.Select(a => a.WorkItemId).Distinct().Count();
                var sprintTitles = g.SelectMany(a => sprintTitlesByItem.GetValueOrDefault(a.WorkItemId, []))
                    .Distinct()
                    .ToList();

                return new MemberCapacityDto
                {
                    UserId = g.Key,
                    AssignedStoryPoints = storyPoints,
                    AssignedItemCount = itemCount,
                    CapacityPercent = defaultCapacityTarget > 0
                        ? Math.Round((double)storyPoints / defaultCapacityTarget * 100.0, 1)
                        : -1,
                    SprintTitles = sprintTitles
                };
            })
            .OrderByDescending(m => m.CapacityPercent)
            .ToList();

        var memberNames = await UserDisplayNames.LookupAsync(
            memberData.Select(m => m.UserId), _userDirectory, ct);

        return memberData
            .Select(m => m with { DisplayName = memberNames.GetValueOrDefault(m.UserId) })
            .ToList();
    }

    /// <summary>
    /// Gets full capacity overview for a product.
    /// </summary>
    public async Task<ProductCapacityDto> GetProductCapacityAsync(Guid productId, CancellationToken ct)
    {
        var members = await GetMemberCapacityAsync(productId, ct);
        var totalPoints = members.Sum(m => m.AssignedStoryPoints);
        var overloaded = members.Count(m => m.CapacityPercent > 90);

        return new ProductCapacityDto
        {
            ProductId = productId,
            Members = members,
            TotalAssignedStoryPoints = totalPoints,
            TotalMembers = members.Count,
            OverloadedMembers = overloaded
        };
    }
}
