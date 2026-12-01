using DotNetCloud.UI.Shared.Services;
using Microsoft.JSInterop;
using Moq;

namespace DotNetCloud.UI.Shared.Tests;

/// <summary>
/// Covers <see cref="ModuleTimeFormatter"/> — the only place a module frame turns a stored UTC instant
/// into viewer-local text.
/// </summary>
/// <remarks>
/// The frame cannot use <c>DateTime.ToLocalTime()</c> or <c>TimeZoneInfo</c> (invariant globalization),
/// so the offset comes from JavaScript per instant. The clock preference comes from the shell's frame
/// payload. Both are asserted here without a browser or a real clock.
/// </remarks>
[TestClass]
public class ModuleTimeFormatterTests
{
    private static readonly DateTimeOffset NowUtc = new(2026, 12, 1, 20, 0, 0, TimeSpan.Zero);

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedTimeProvider(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    [TestMethod]
    public async Task FormatAsync_DateAndTime_Hour12_UsesAmPm()
    {
        var formatter = CreateFormatter(_ => -360, use24HourClock: false);

        var text = await formatter.FormatAsync(new DateTime(2026, 12, 1, 18, 5, 0, DateTimeKind.Utc), TimestampKind.DateAndTime);

        Assert.AreEqual("Dec 1, 2026 12:05 PM", text);
    }

    [TestMethod]
    public async Task FormatAsync_Time_Hour24_UsesTwentyFourHour()
    {
        var formatter = CreateFormatter(_ => -360, use24HourClock: true);

        var text = await formatter.FormatAsync(new DateTime(2026, 12, 1, 18, 5, 0, DateTimeKind.Utc), TimestampKind.Time);

        Assert.AreEqual("12:05", text);
    }

    [TestMethod]
    public async Task FormatAsync_Auto_TodayShowsTheTime()
    {
        var formatter = CreateFormatter(_ => -360, use24HourClock: false);

        var text = await formatter.FormatAsync(new DateTime(2026, 12, 1, 18, 5, 0, DateTimeKind.Utc), TimestampKind.Auto);

        Assert.AreEqual("12:05 PM", text);
    }

    [TestMethod]
    public async Task FormatAsync_Auto_OlderThisYearShowsTheShortDate()
    {
        var formatter = CreateFormatter(_ => -360, use24HourClock: false);

        var text = await formatter.FormatAsync(new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc), TimestampKind.Auto);

        Assert.AreEqual("Jun 15", text);
    }

    [TestMethod]
    public async Task FormatAsync_Auto_PreviousYearShowsTheFullDate()
    {
        var formatter = CreateFormatter(_ => -360, use24HourClock: false);

        var text = await formatter.FormatAsync(new DateTime(2025, 6, 15, 12, 0, 0, DateTimeKind.Utc), TimestampKind.Auto);

        Assert.AreEqual("Jun 15, 2025", text);
    }

    [TestMethod]
    public async Task FormatAsync_UsesTheOffsetSuppliedForThatInstant()
    {
        // The same time zone across a DST boundary: winter is UTC-6, summer is UTC-5. Asking for the
        // offset of each instant is what keeps this correct without ICU in the frame.
        var formatter = CreateFormatter(iso => iso.StartsWith("2026-01", StringComparison.Ordinal) ? -360 : -300, use24HourClock: true);

        var winter = await formatter.FormatAsync(new DateTime(2026, 1, 15, 18, 0, 0, DateTimeKind.Utc), TimestampKind.Time);
        var summer = await formatter.FormatAsync(new DateTime(2026, 7, 15, 18, 0, 0, DateTimeKind.Utc), TimestampKind.Time);

        Assert.AreEqual("12:00", winter);
        Assert.AreEqual("13:00", summer);
    }

    [TestMethod]
    public async Task GetOffsetMinutesAsync_TwoInstantsInTheSameHour_AsksJavaScriptOnce()
    {
        var js = CreateJs(_ => -360);
        var formatter = new ModuleTimeFormatter(js.Object);

        var first = await formatter.GetOffsetMinutesAsync(new DateTime(2026, 1, 15, 18, 1, 0, DateTimeKind.Utc));
        var second = await formatter.GetOffsetMinutesAsync(new DateTime(2026, 1, 15, 18, 59, 0, DateTimeKind.Utc));

        Assert.AreEqual(first, second);
        js.Verify(x => x.InvokeAsync<int>("dncModuleFrame.utcOffsetMinutes", It.IsAny<object[]>()), Times.Once);
    }

    [TestMethod]
    public async Task GetOffsetMinutesAsync_InteropUnavailable_ReturnsZeroInsteadOfThrowing()
    {
        var js = new Mock<IJSRuntime>();
        js.Setup(x => x.InvokeAsync<int>("dncModuleFrame.utcOffsetMinutes", It.IsAny<object[]>()))
            .ThrowsAsync(new InvalidOperationException("JavaScript interop calls cannot be issued at this time."));

        var offset = await new ModuleTimeFormatter(js.Object)
            .GetOffsetMinutesAsync(new DateTime(2026, 1, 15, 18, 0, 0, DateTimeKind.Utc));

        Assert.AreEqual(0, offset);
    }

    [TestMethod]
    public void FormatIso_UtcInstant_RendersTheUtcIsoValue()
    {
        Assert.AreEqual("2026-12-01T12:34:56Z", ModuleTimeFormatter.FormatIso(new DateTime(2026, 12, 1, 12, 34, 56, DateTimeKind.Utc)));
        Assert.AreEqual(string.Empty, ModuleTimeFormatter.FormatIso(default));
    }

    private static Mock<IJSRuntime> CreateJs(Func<string, int> offsetByIso)
    {
        var js = new Mock<IJSRuntime>();
        js.Setup(x => x.InvokeAsync<int>("dncModuleFrame.utcOffsetMinutes", It.IsAny<object[]>()))
            .Returns((string _, object[] args) => new ValueTask<int>(offsetByIso((string)args[0]!)));

        return js;
    }

    private static ModuleTimeFormatter CreateFormatter(Func<string, int> offsetByIso, bool use24HourClock) =>
        new(CreateJs(offsetByIso).Object)
        {
            Use24HourClock = use24HourClock,
            Clock = new FixedTimeProvider(NowUtc),
        };
}
