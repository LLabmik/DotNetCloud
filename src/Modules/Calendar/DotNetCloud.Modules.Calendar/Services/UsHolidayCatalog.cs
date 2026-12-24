using System.Security.Cryptography;
using System.Text;
using DotNetCloud.Core.DTOs;

namespace DotNetCloud.Modules.Calendar.Services;

/// <summary>Category of a built-in US holiday or observance.</summary>
public enum UsHolidayCategory
{
    /// <summary>A US federal holiday.</summary>
    FederalHoliday,

    /// <summary>A US national observance.</summary>
    NationalObservance
}

/// <summary>
/// Definition of a recurring US holiday or observance. Either a fixed calendar date
/// (<see cref="Day"/>) or an ordinal weekday within a month (<see cref="Weekday"/> + <see cref="Ordinal"/>).
/// </summary>
/// <param name="Name">Display name of the holiday.</param>
/// <param name="Category">Whether the entry is a federal holiday or a national observance.</param>
/// <param name="Month">Month of the year (1-12).</param>
/// <param name="Day">Fixed day of month, if the holiday is on the same date every year.</param>
/// <param name="Weekday">Weekday for ordinal rules (e.g., Monday).</param>
/// <param name="Ordinal">Weekday occurrence within the month: 1 = first, 4 = fourth, -1 = last.</param>
public sealed record UsHolidayDefinition(
    string Name,
    UsHolidayCategory Category,
    int Month,
    int? Day = null,
    DayOfWeek? Weekday = null,
    int? Ordinal = null)
{
    /// <summary>Resolves the date of this holiday for the given year.</summary>
    /// <param name="year">Calendar year.</param>
    /// <returns>The holiday date in that year.</returns>
    public DateOnly GetDate(int year)
    {
        if (Day is int day)
        {
            return new DateOnly(year, Month, day);
        }

        if (Weekday is not DayOfWeek weekday || Ordinal is not int ordinal || ordinal == 0)
        {
            throw new InvalidOperationException($"Holiday '{Name}' has no valid recurrence definition.");
        }

        if (ordinal > 0)
        {
            var firstOfMonth = new DateOnly(year, Month, 1);
            var offset = ((int)weekday - (int)firstOfMonth.DayOfWeek + 7) % 7;
            return firstOfMonth.AddDays(offset + 7 * (ordinal - 1));
        }

        var lastOfMonth = new DateOnly(year, Month, DateTime.DaysInMonth(year, Month));
        var back = ((int)lastOfMonth.DayOfWeek - (int)weekday + 7) % 7;
        return lastOfMonth.AddDays(-back - 7 * (-ordinal - 1));
    }
}

/// <summary>Occurrence of a built-in holiday on a specific date.</summary>
/// <param name="Definition">Holiday definition.</param>
/// <param name="Date">Occurrence date.</param>
public sealed record UsHolidayOccurrence(UsHolidayDefinition Definition, DateOnly Date);

/// <summary>Built-in catalog of US federal holidays and national observances.</summary>
public static class UsHolidayCatalog
{
    /// <summary>Color used for US federal holiday entries.</summary>
    public const string FederalHolidayColor = "#dc2626";

    /// <summary>Color used for US national observance entries.</summary>
    public const string NationalObservanceColor = "#0ea5e9";

    /// <summary>US federal holidays.</summary>
    public static IReadOnlyList<UsHolidayDefinition> FederalHolidays { get; } =
    [
        new("New Year's Day", UsHolidayCategory.FederalHoliday, 1, Day: 1),
        new("Birthday of Martin Luther King, Jr.", UsHolidayCategory.FederalHoliday, 1, Weekday: DayOfWeek.Monday, Ordinal: 3),
        new("Washington's Birthday", UsHolidayCategory.FederalHoliday, 2, Weekday: DayOfWeek.Monday, Ordinal: 3),
        new("Memorial Day", UsHolidayCategory.FederalHoliday, 5, Weekday: DayOfWeek.Monday, Ordinal: -1),
        new("Juneteenth National Independence Day", UsHolidayCategory.FederalHoliday, 6, Day: 19),
        new("Independence Day", UsHolidayCategory.FederalHoliday, 7, Day: 4),
        new("Labor Day", UsHolidayCategory.FederalHoliday, 9, Weekday: DayOfWeek.Monday, Ordinal: 1),
        new("Columbus Day", UsHolidayCategory.FederalHoliday, 10, Weekday: DayOfWeek.Monday, Ordinal: 2),
        new("Veterans Day", UsHolidayCategory.FederalHoliday, 11, Day: 11),
        new("Thanksgiving Day", UsHolidayCategory.FederalHoliday, 11, Weekday: DayOfWeek.Thursday, Ordinal: 4),
        new("Christmas Day", UsHolidayCategory.FederalHoliday, 12, Day: 25),
    ];

    /// <summary>US national observances.</summary>
    public static IReadOnlyList<UsHolidayDefinition> NationalObservances { get; } =
    [
        new("Groundhog Day", UsHolidayCategory.NationalObservance, 2, Day: 2),
        new("Valentine's Day", UsHolidayCategory.NationalObservance, 2, Day: 14),
        new("St. Patrick's Day", UsHolidayCategory.NationalObservance, 3, Day: 17),
        new("Earth Day", UsHolidayCategory.NationalObservance, 4, Day: 22),
        new("Flag Day", UsHolidayCategory.NationalObservance, 6, Day: 14),
        new("Patriot Day", UsHolidayCategory.NationalObservance, 9, Day: 11),
        new("Halloween", UsHolidayCategory.NationalObservance, 10, Day: 31),
        new("Pearl Harbor Remembrance Day", UsHolidayCategory.NationalObservance, 12, Day: 7),
    ];

    /// <summary>
    /// Enumerates holiday occurrences within an inclusive date range for the selected groups,
    /// ordered by date.
    /// </summary>
    /// <param name="includeFederalHolidays">Include US federal holidays.</param>
    /// <param name="includeNationalObservances">Include US national observances.</param>
    /// <param name="from">Inclusive range start.</param>
    /// <param name="to">Inclusive range end.</param>
    /// <returns>Occurrences within the range.</returns>
    public static IEnumerable<UsHolidayOccurrence> GetOccurrences(
        bool includeFederalHolidays,
        bool includeNationalObservances,
        DateOnly from,
        DateOnly to)
    {
        if (from > to)
        {
            return [];
        }

        var definitions = new List<UsHolidayDefinition>();
        if (includeFederalHolidays)
        {
            definitions.AddRange(FederalHolidays);
        }

        if (includeNationalObservances)
        {
            definitions.AddRange(NationalObservances);
        }

        var occurrences = new List<UsHolidayOccurrence>();
        for (var year = from.Year; year <= to.Year; year++)
        {
            foreach (var definition in definitions)
            {
                var date = definition.GetDate(year);
                if (date >= from && date <= to)
                {
                    occurrences.Add(new UsHolidayOccurrence(definition, date));
                }
            }
        }

        occurrences.Sort((a, b) => a.Date.CompareTo(b.Date));
        return occurrences;
    }

    /// <summary>Creates a stable, unique event id for a holiday occurrence.</summary>
    /// <param name="holidayName">Holiday display name.</param>
    /// <param name="date">Occurrence date.</param>
    /// <returns>Deterministic event id.</returns>
    public static Guid GetOccurrenceId(string holidayName, DateOnly date)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"us-holiday:{holidayName}:{date:yyyy-MM-dd}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    /// <summary>
    /// Creates a read-only all-day event DTO for a holiday occurrence. Both start and end
    /// are the same instant so the entry renders on exactly one day.
    /// </summary>
    /// <param name="occurrence">Holiday occurrence.</param>
    /// <param name="calendarId">Calendar the overlay is shown for.</param>
    /// <param name="createdByUserId">Current user id.</param>
    /// <param name="startUtc">UTC instant corresponding to local midnight of the occurrence date.</param>
    /// <param name="timestampUtc">UTC timestamp used for the synthetic audit fields.</param>
    /// <returns>The synthetic event DTO.</returns>
    public static CalendarEventDto CreateEvent(
        UsHolidayOccurrence occurrence,
        Guid calendarId,
        Guid createdByUserId,
        DateTime startUtc,
        DateTime timestampUtc)
    {
        return new CalendarEventDto
        {
            Id = GetOccurrenceId(occurrence.Definition.Name, occurrence.Date),
            CalendarId = calendarId,
            CreatedByUserId = createdByUserId,
            Title = occurrence.Definition.Name,
            StartUtc = startUtc,
            EndUtc = startUtc,
            IsAllDay = true,
            Color = occurrence.Definition.Category == UsHolidayCategory.FederalHoliday
                ? FederalHolidayColor
                : NationalObservanceColor,
            CreatedAt = timestampUtc,
            UpdatedAt = timestampUtc
        };
    }
}
