using DotNetCloud.Core.DTOs;
using DotNetCloud.Modules.Calendar.Models;

namespace DotNetCloud.Modules.Calendar.Services;

/// <summary>
/// HTTP API client for Calendar REST endpoints.
/// </summary>
public interface ICalendarApiClient
{
    Task<IReadOnlyList<CalendarDto>> ListCalendarsAsync(CancellationToken cancellationToken = default);
    Task<CalendarDto?> CreateCalendarAsync(CreateCalendarDto dto, CancellationToken cancellationToken = default);
    Task<CalendarDto?> UpdateCalendarAsync(Guid calendarId, UpdateCalendarDto dto, CancellationToken cancellationToken = default);
    Task DeleteCalendarAsync(Guid calendarId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CalendarEventDto>> ListEventsAsync(Guid calendarId, DateTime? startUtc, DateTime? endUtc, CancellationToken cancellationToken = default);
    Task<CalendarEventDto?> CreateEventAsync(CreateCalendarEventDto dto, CancellationToken cancellationToken = default);
    Task<CalendarEventDto?> UpdateEventAsync(Guid eventId, UpdateCalendarEventDto dto, CancellationToken cancellationToken = default);
    Task<CalendarEventDto?> GetEventAsync(Guid eventId, CancellationToken cancellationToken = default);
    Task DeleteEventAsync(Guid eventId, CancellationToken cancellationToken = default);

    // RSVP
    Task<CalendarEventDto?> RsvpAsync(Guid eventId, EventRsvpDto rsvp, CancellationToken cancellationToken = default);

    // Search
    Task<IReadOnlyList<CalendarEventDto>> SearchEventsAsync(string? query, DateTime? from, DateTime? to, int skip = 0, int take = 50, CancellationToken cancellationToken = default);

    // Sharing
    Task<IReadOnlyList<CalendarShareResponse>> ListSharesAsync(Guid calendarId, CancellationToken cancellationToken = default);
    Task<CalendarShareResponse?> ShareCalendarAsync(Guid calendarId, Guid? userId, Guid? teamId, string permission = "ReadOnly", CancellationToken cancellationToken = default);
    Task RevokeShareAsync(Guid shareId, CancellationToken cancellationToken = default);

    // Shared with me (aggregated surfaces — Files virtual folders)
    Task<IReadOnlyList<CalendarSharedItem>> ListSharedWithMeAsync(CancellationToken cancellationToken = default);

    // Import/Export
    Task<string> ExportCalendarICalAsync(Guid calendarId, CancellationToken cancellationToken = default);
    Task ImportICalAsync(Guid calendarId, string iCalText, CancellationToken cancellationToken = default);

    // Contact search (delegates to Contacts module)
    Task<IReadOnlyList<ContactSearchResultDto>> SearchContactsAsync(string query, int maxResults = 10, CancellationToken cancellationToken = default);
}

/// <summary>
/// Represents a contact search result for attendee autocomplete in the Calendar event editor.
/// </summary>
/// <remarks>
/// Mirrored in <c>DotNetCloud.Core.Services.ModuleApis</c> for the core gRPC client;
/// keep the two in sync.
/// </remarks>
public sealed record ContactSearchResultDto
{
    /// <summary>The unique identifier of the contact.</summary>
    public required Guid ContactId { get; init; }

    /// <summary>The display name of the contact.</summary>
    public required string DisplayName { get; init; }

    /// <summary>Email addresses associated with this contact.</summary>
    public required IReadOnlyList<ContactSearchEmailDto> Emails { get; init; }
}

/// <summary>
/// An email address belonging to a contact search result.
/// </summary>
/// <remarks>
/// Deliberately a record rather than a value tuple: System.Text.Json serializes ValueTuple
/// fields as <c>{}</c>, which silently dropped the addresses over the REST transport.
/// </remarks>
public sealed record ContactSearchEmailDto
{
    /// <summary>The email address.</summary>
    public required string Address { get; init; }

    /// <summary>Label for the address (e.g. "work", "home", "other").</summary>
    public required string Label { get; init; }
}

/// <summary>
/// Share response deserialized from the CalendarShare entity returned by the server.
/// </summary>
public sealed record CalendarShareResponse
{
    /// <summary>Share ID.</summary>
    public Guid Id { get; init; }

    /// <summary>Calendar ID.</summary>
    public Guid CalendarId { get; init; }

    /// <summary>User the calendar is shared with.</summary>
    public Guid? SharedWithUserId { get; init; }

    /// <summary>Team the calendar is shared with.</summary>
    public Guid? SharedWithTeamId { get; init; }

    /// <summary>Permission level.</summary>
    public CalendarSharePermission Permission { get; init; } = CalendarSharePermission.ReadOnly;

    /// <summary>When the share was created.</summary>
    public DateTime CreatedAt { get; init; }

    /// <summary>User who created the share.</summary>
    public Guid? CreatedByUserId { get; init; }
}
