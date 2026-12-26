using DotNetCloud.Modules.Calendar.Services;

namespace DotNetCloud.Modules.Calendar.Tests;

/// <summary>Tests for <see cref="UsHolidayCatalog"/> date computation and range selection.</summary>
[TestClass]
public class UsHolidayCatalogTests
{
    [TestMethod]
    public void Catalog_FederalHolidays_Contains11Entries()
    {
        Assert.AreEqual(11, UsHolidayCatalog.FederalHolidays.Count);
    }

    [TestMethod]
    public void Catalog_NationalObservances_Contains8Entries()
    {
        Assert.AreEqual(8, UsHolidayCatalog.NationalObservances.Count);
    }

    [TestMethod]
    public void GetDate_FixedDate_ReturnsSameDateEveryYear()
    {
        var independenceDay = UsHolidayCatalog.FederalHolidays.Single(h => h.Name == "Independence Day");

        Assert.AreEqual(new DateOnly(2026, 7, 4), independenceDay.GetDate(2026));
        Assert.AreEqual(new DateOnly(2030, 7, 4), independenceDay.GetDate(2030));
    }

    [TestMethod]
    public void GetDate_ThirdMondayInJanuary_ReturnsCorrectDate()
    {
        var mlkDay = UsHolidayCatalog.FederalHolidays.Single(h => h.Name == "Birthday of Martin Luther King, Jr.");

        Assert.AreEqual(new DateOnly(2026, 1, 19), mlkDay.GetDate(2026));
        Assert.AreEqual(new DateOnly(2027, 1, 18), mlkDay.GetDate(2027));
    }

    [TestMethod]
    public void GetDate_LastMondayInMay_ReturnsCorrectDate()
    {
        var memorialDay = UsHolidayCatalog.FederalHolidays.Single(h => h.Name == "Memorial Day");

        Assert.AreEqual(new DateOnly(2026, 5, 25), memorialDay.GetDate(2026));
        Assert.AreEqual(new DateOnly(2027, 5, 31), memorialDay.GetDate(2027));
    }

    [TestMethod]
    public void GetDate_FourthThursdayInNovember_ReturnsCorrectDate()
    {
        var thanksgiving = UsHolidayCatalog.FederalHolidays.Single(h => h.Name == "Thanksgiving Day");

        Assert.AreEqual(new DateOnly(2026, 11, 26), thanksgiving.GetDate(2026));
    }

    [TestMethod]
    public void GetOccurrences_FederalOnly_ReturnsOnlyFederalHolidaysInRange()
    {
        var result = UsHolidayCatalog.GetOccurrences(
            includeFederalHolidays: true,
            includeNationalObservances: false,
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 3, 31)).ToList();

        Assert.AreEqual(3, result.Count);
        Assert.AreEqual("New Year's Day", result[0].Definition.Name);
        Assert.AreEqual("Birthday of Martin Luther King, Jr.", result[1].Definition.Name);
        Assert.AreEqual("Washington's Birthday", result[2].Definition.Name);
        Assert.IsTrue(result.All(o => o.Definition.Category == UsHolidayCategory.FederalHoliday));
    }

    [TestMethod]
    public void GetOccurrences_ObservancesOnly_ExcludesFederalHolidays()
    {
        var result = UsHolidayCatalog.GetOccurrences(
            includeFederalHolidays: false,
            includeNationalObservances: true,
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 2, 28)).ToList();

        Assert.AreEqual(2, result.Count);
        Assert.IsTrue(result.All(o => o.Definition.Category == UsHolidayCategory.NationalObservance));
        Assert.AreEqual(new DateOnly(2026, 2, 2), result[0].Date);
        Assert.AreEqual(new DateOnly(2026, 2, 14), result[1].Date);
    }

    [TestMethod]
    public void GetOccurrences_NeitherGroupEnabled_ReturnsEmpty()
    {
        var result = UsHolidayCatalog.GetOccurrences(
            includeFederalHolidays: false,
            includeNationalObservances: false,
            new DateOnly(2026, 1, 1),
            new DateOnly(2026, 12, 31)).ToList();

        Assert.AreEqual(0, result.Count);
    }

    [TestMethod]
    public void GetOccurrenceId_SameNameAndDate_ReturnsSameId()
    {
        var date = new DateOnly(2026, 7, 4);

        Assert.AreEqual(
            UsHolidayCatalog.GetOccurrenceId("Independence Day", date),
            UsHolidayCatalog.GetOccurrenceId("Independence Day", date));
    }

    [TestMethod]
    public void GetOccurrenceId_DifferentDate_ReturnsDifferentId()
    {
        Assert.AreNotEqual(
            UsHolidayCatalog.GetOccurrenceId("Independence Day", new DateOnly(2026, 7, 4)),
            UsHolidayCatalog.GetOccurrenceId("Independence Day", new DateOnly(2027, 7, 4)));
    }

    [TestMethod]
    public void CreateEvent_FederalHoliday_BuildsReadOnlyAllDayEventMatchingLocalDate()
    {
        var occurrence = UsHolidayCatalog.GetOccurrences(
            includeFederalHolidays: true,
            includeNationalObservances: false,
            new DateOnly(2026, 7, 4),
            new DateOnly(2026, 7, 4)).Single();
        var timeZone = TimeZoneInfo.CreateCustomTimeZone("test-utc-5", TimeSpan.FromHours(-5), "Test", "Test");
        var startUtc = TimeZoneInfo.ConvertTimeToUtc(occurrence.Date.ToDateTime(TimeOnly.MinValue), timeZone);
        var timestamp = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var calendarId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();

        var dto = UsHolidayCatalog.CreateEvent(occurrence, calendarId, userId, startUtc, timestamp);

        Assert.AreEqual(UsHolidayCatalog.GetOccurrenceId("Independence Day", occurrence.Date), dto.Id);
        Assert.AreEqual(calendarId, dto.CalendarId);
        Assert.AreEqual(userId, dto.CreatedByUserId);
        Assert.AreEqual("Independence Day", dto.Title);
        Assert.AreEqual(startUtc, dto.StartUtc);
        Assert.AreEqual(startUtc, dto.EndUtc);
        Assert.IsTrue(dto.IsAllDay);
        Assert.AreEqual(UsHolidayCatalog.FederalHolidayColor, dto.Color);
        Assert.AreEqual(timestamp, dto.CreatedAt);
        Assert.AreEqual(timestamp, dto.UpdatedAt);
        Assert.AreEqual(occurrence.Date, DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(dto.StartUtc, timeZone)));
    }

    [TestMethod]
    public void CreateEvent_NationalObservance_UsesObservanceColor()
    {
        var occurrence = UsHolidayCatalog.GetOccurrences(
            includeFederalHolidays: false,
            includeNationalObservances: true,
            new DateOnly(2026, 10, 31),
            new DateOnly(2026, 10, 31)).Single();
        var startUtc = new DateTime(2026, 10, 31, 0, 0, 0, DateTimeKind.Utc);

        var dto = UsHolidayCatalog.CreateEvent(
            occurrence, Guid.NewGuid(), Guid.NewGuid(), startUtc, DateTime.UtcNow);

        Assert.AreEqual("Halloween", dto.Title);
        Assert.AreEqual(UsHolidayCatalog.NationalObservanceColor, dto.Color);
        Assert.IsTrue(dto.IsAllDay);
    }
}
