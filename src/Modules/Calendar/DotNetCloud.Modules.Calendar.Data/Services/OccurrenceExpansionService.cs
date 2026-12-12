using DotNetCloud.Core;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Modules.Calendar.Models;
using DotNetCloud.Modules.Calendar.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ITeamDirectory = DotNetCloud.Core.Capabilities.ITeamDirectory;

namespace DotNetCloud.Modules.Calendar.Data.Services;

/// <summary>
/// Expands recurring events using <see cref="IRecurrenceEngine"/> and merges
/// them with concrete events, respecting exception overrides.
/// </summary>
public sealed class OccurrenceExpansionService : IOccurrenceExpansionService
{
    private readonly CalendarDbContext _db;
    private readonly IRecurrenceEngine _recurrenceEngine;
    private readonly ITeamDirectory? _teamDirectory;
    private readonly ILogger<OccurrenceExpansionService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="OccurrenceExpansionService"/> class.
    /// </summary>
    public OccurrenceExpansionService(
        CalendarDbContext db,
        IRecurrenceEngine recurrenceEngine,
        ILogger<OccurrenceExpansionService> logger,
        ITeamDirectory? teamDirectory = null)
    {
        _db = db;
        _recurrenceEngine = recurrenceEngine;
        _teamDirectory = teamDirectory;
        _logger = logger;
    }

    /// <summary>
    /// Resolves the caller's team IDs for team-share access checks (empty when the
    /// team directory capability is unavailable).
    /// </summary>
    private async Task<Guid[]> GetCallerTeamIdsAsync(CallerContext caller, CancellationToken cancellationToken)
    {
        if (_teamDirectory is null)
        {
            return [];
        }

        try
        {
            var teams = await _teamDirectory.GetTeamsForUserAsync(caller.UserId, cancellationToken);
            return teams.Select(t => t.Id).ToArray();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to resolve team memberships for {UserId}", caller.UserId);
            return [];
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<CalendarEventDto>> ListExpandedEventsAsync(
        Guid calendarId,
        CallerContext caller,
        DateTime from,
        DateTime to,
        int skip = 0,
        int take = 200,
        CancellationToken cancellationToken = default)
    {
        var teamIds = await GetCallerTeamIdsAsync(caller, cancellationToken);

        // 1. Fetch non-recurring events in the window.
        var concreteEvents = await _db.CalendarEvents
            .Include(e => e.Calendar)
            .Include(e => e.Attendees)
            .Include(e => e.Reminders)
            .AsNoTracking()
            .Where(e => e.CalendarId == calendarId
                && e.RecurrenceRule == null
                && e.RecurringEventId == null
                && e.EndUtc >= from && e.StartUtc <= to
                && (e.Calendar!.OwnerId == caller.UserId
                    || e.Calendar.Shares.Any(s => s.SharedWithUserId == caller.UserId
                        || (s.SharedWithTeamId != null && teamIds.Contains(s.SharedWithTeamId.Value)))))
            .ToListAsync(cancellationToken);

        // 2. Fetch recurring master events in this calendar.
        var recurringMasters = await _db.CalendarEvents
            .Include(e => e.Calendar)
            .Include(e => e.Attendees)
            .Include(e => e.Reminders)
            .Include(e => e.Exceptions)
            .AsNoTracking()
            .Where(e => e.CalendarId == calendarId
                && e.RecurrenceRule != null
                && e.RecurringEventId == null
                && (e.Calendar!.OwnerId == caller.UserId
                    || e.Calendar.Shares.Any(s => s.SharedWithUserId == caller.UserId
                        || (s.SharedWithTeamId != null && teamIds.Contains(s.SharedWithTeamId.Value)))))
            .ToListAsync(cancellationToken);

        // 3. Fetch exception instances for these masters (already stored in the DB).
        var exceptionEvents = await _db.CalendarEvents
            .Include(e => e.Calendar)
            .Include(e => e.Attendees)
            .Include(e => e.Reminders)
            .AsNoTracking()
            .Where(e => e.RecurringEventId != null
                && e.CalendarId == calendarId
                && e.EndUtc >= from && e.StartUtc <= to)
            .ToListAsync(cancellationToken);

        // 4. Expand recurrence and merge.
        var results = new List<CalendarEventDto>();

        // Add concrete events
        results.AddRange(concreteEvents.Select(MapToDto));

        // Add exception instances that fall in the window
        results.AddRange(exceptionEvents.Select(MapToDto));

        // Expand recurring masters
        foreach (var master in recurringMasters)
        {
            var duration = master.EndUtc - master.StartUtc;

            // Recurrence must be stepped on the calendar's wall clock, not on UTC. A weekly
            // 09:00 Europe/Berlin meeting is stored as 08:00 UTC; expanding in UTC keeps it at
            // 08:00 UTC for ever and it renders as 10:00 local after the spring DST change.
            // All-day events stay on the old UTC anchor (their value is a date, not an instant).
            var timeZone = master.IsAllDay ? TimeZoneInfo.Utc : ResolveTimeZone(master.Calendar?.Timezone);

            var excludedDates = new HashSet<DateTime>(
                master.Exceptions
                    .Where(ex => ex.OriginalStartUtc.HasValue)
                    .Select(ex => ToWallClock(ex.OriginalStartUtc!.Value, timeZone)));

            try
            {
                var occurrences = _recurrenceEngine.Expand(
                    master.RecurrenceRule!,
                    AsEngineStamp(ToWallClock(master.StartUtc, timeZone)),
                    duration,
                    AsEngineStamp(ToWallClock(from, timeZone)),
                    AsEngineStamp(ToWallClock(to, timeZone)),
                    excludedDates.Select(AsEngineStamp).ToHashSet());

                foreach (var occ in occurrences)
                {
                    var occurrenceStartUtc = ToUtc(occ.StartUtc, timeZone);
                    var occurrenceEndUtc = ToUtc(occ.EndUtc, timeZone);

                    // Generate a virtual event DTO for each occurrence.
                    // The ID remains the master's ID; the start/end are the occurrence times.
                    results.Add(new CalendarEventDto
                    {
                        Id = master.Id,
                        CalendarId = master.CalendarId,
                        CreatedByUserId = master.CreatedByUserId,
                        Title = master.Title,
                        Description = master.Description,
                        Location = master.Location,
                        StartUtc = occurrenceStartUtc,
                        EndUtc = occurrenceEndUtc,
                        IsAllDay = master.IsAllDay,
                        Status = master.Status,
                        RecurrenceRule = master.RecurrenceRule,
                        RecurringEventId = null,
                        OriginalStartUtc = occurrenceStartUtc,
                        Color = master.Color,
                        Url = master.Url,
                        IsDeleted = false,
                        CreatedAt = master.CreatedAt,
                        UpdatedAt = master.UpdatedAt,
                        Attendees = master.Attendees.Select(a => new EventAttendeeDto
                        {
                            UserId = a.UserId,
                            Email = a.Email,
                            DisplayName = a.DisplayName,
                            Role = a.Role,
                            Status = a.Status
                        }).ToList(),
                        Reminders = master.Reminders.Select(r => new EventReminderDto
                        {
                            Method = r.Method,
                            MinutesBefore = r.MinutesBefore
                        }).ToList(),
                        ETag = master.ETag
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Failed to expand recurrence for event {EventId} with rule '{RRule}'",
                    master.Id, master.RecurrenceRule);
            }
        }

        // Sort by start time and apply pagination.
        return results
            .OrderBy(e => e.StartUtc)
            .Skip(skip)
            .Take(take)
            .ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<CalendarEventDto>> SearchExpandedEventsAsync(
        CallerContext caller,
        string? query = null,
        DateTime? from = null,
        DateTime? to = null,
        int skip = 0,
        int take = 200,
        CancellationToken cancellationToken = default)
    {
        // Default window: 1 year back / 1 year forward if not specified
        var windowStart = from ?? DateTime.UtcNow.AddYears(-1);
        var windowEnd = to ?? DateTime.UtcNow.AddYears(1);

        // Get the user's calendar IDs
        var teamIds = await GetCallerTeamIdsAsync(caller, cancellationToken);
        var calendarIds = await _db.Calendars
            .AsNoTracking()
            .Where(c => c.OwnerId == caller.UserId
                || c.Shares.Any(s => s.SharedWithUserId == caller.UserId
                    || (s.SharedWithTeamId != null && teamIds.Contains(s.SharedWithTeamId.Value))))
            .Select(c => c.Id)
            .ToListAsync(cancellationToken);

        var allResults = new List<CalendarEventDto>();

        foreach (var calId in calendarIds)
        {
            var expanded = await ListExpandedEventsAsync(
                calId, caller, windowStart, windowEnd, 0, 10000, cancellationToken);
            allResults.AddRange(expanded);
        }

        // Apply text search filter if provided.
        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim();
            allResults = allResults
                .Where(e =>
                    e.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    (e.Description is not null && e.Description.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    (e.Location is not null && e.Location.Contains(term, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        return allResults
            .OrderBy(e => e.StartUtc)
            .Skip(skip)
            .Take(take)
            .ToList();
    }

    /// <summary>
    /// Resolves the calendar's IANA time zone, falling back to UTC when the value is missing or
    /// the host does not know it.
    /// </summary>
    /// <param name="timeZoneId">IANA identifier stored on the calendar.</param>
    /// <returns>The resolved zone.</returns>
    private TimeZoneInfo ResolveTimeZone(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId))
        {
            return TimeZoneInfo.Utc;
        }

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (TimeZoneNotFoundException)
        {
            _logger.LogWarning(
                "Unknown calendar time zone {TimeZoneId}; falling back to UTC",
                LogSanitizer.Sanitize(timeZoneId));
            return TimeZoneInfo.Utc;
        }
        catch (InvalidTimeZoneException)
        {
            _logger.LogWarning(
                "Invalid calendar time zone {TimeZoneId}; falling back to UTC",
                LogSanitizer.Sanitize(timeZoneId));
            return TimeZoneInfo.Utc;
        }
    }

    /// <summary>Converts a UTC instant to the zone's wall-clock value (Kind Unspecified).</summary>
    private static DateTime ToWallClock(DateTime utc, TimeZoneInfo timeZone)
    {
        var value = utc.Kind == DateTimeKind.Utc ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        return TimeZoneInfo.ConvertTimeFromUtc(value, timeZone);
    }

    /// <summary>
    /// The recurrence engine compares and stamps values with <see cref="DateTimeKind.Utc"/> but
    /// treats them as plain wall-clock components. Tag the local value as UTC so the engine's
    /// comparisons work, then convert each result back with <see cref="ToUtc"/>.
    /// </summary>
    private static DateTime AsEngineStamp(DateTime wallClock) =>
        DateTime.SpecifyKind(wallClock, DateTimeKind.Utc);

    /// <summary>
    /// Converts an engine wall-clock stamp back to UTC. A wall-clock value inside a spring-forward
    /// gap does not exist; move it forward by the DST delta so the occurrence still appears.
    /// </summary>
    private static DateTime ToUtc(DateTime engineStamp, TimeZoneInfo timeZone)
    {
        var wallClock = DateTime.SpecifyKind(engineStamp, DateTimeKind.Unspecified);

        if (timeZone.IsInvalidTime(wallClock))
        {
            var gap = timeZone.GetAdjustmentRules()
                .Where(rule => rule.DateStart <= wallClock && wallClock <= rule.DateEnd)
                .Select(rule => rule.DaylightDelta)
                .FirstOrDefault();

            if (gap <= TimeSpan.Zero)
            {
                gap = TimeSpan.FromHours(1);
            }

            wallClock = wallClock.Add(gap);
        }

        return TimeZoneInfo.ConvertTimeToUtc(wallClock, timeZone);
    }

    private static CalendarEventDto MapToDto(CalendarEvent e)
    {
        return new CalendarEventDto
        {
            Id = e.Id,
            CalendarId = e.CalendarId,
            CreatedByUserId = e.CreatedByUserId,
            Title = e.Title,
            Description = e.Description,
            Location = e.Location,
            StartUtc = e.StartUtc,
            EndUtc = e.EndUtc,
            IsAllDay = e.IsAllDay,
            Status = e.Status,
            RecurrenceRule = e.RecurrenceRule,
            RecurringEventId = e.RecurringEventId,
            OriginalStartUtc = e.OriginalStartUtc,
            Color = e.Color,
            Url = e.Url,
            IsDeleted = e.IsDeleted,
            CreatedAt = e.CreatedAt,
            UpdatedAt = e.UpdatedAt,
            Attendees = e.Attendees.Select(a => new EventAttendeeDto
            {
                UserId = a.UserId,
                Email = a.Email,
                DisplayName = a.DisplayName,
                Role = a.Role,
                Status = a.Status
            }).ToList(),
            Reminders = e.Reminders.Select(r => new EventReminderDto
            {
                Method = r.Method,
                MinutesBefore = r.MinutesBefore
            }).ToList(),
            ETag = e.ETag
        };
    }
}
