using System.Globalization;
using Microsoft.JSInterop;

namespace DotNetCloud.UI.Shared.Services;

/// <summary>How a stored UTC instant should be rendered.</summary>
public enum TimestampKind
{
    /// <summary>Time for today, a short date within the current year, a full date otherwise.</summary>
    Auto,

    /// <summary>The time of day only.</summary>
    Time,

    /// <summary>A full date and the time of day.</summary>
    DateAndTime,
}

/// <summary>
/// Formats UTC instants for a module UI running inside a sandboxed frame.
/// </summary>
/// <remarks>
/// <para>
/// The module frame is built with <c>InvariantGlobalization</c>: <see cref="TimeZoneInfo.Local"/> is
/// UTC and an IANA id cannot be resolved, so <see cref="DateTime.ToLocalTime"/> is wrong by design.
/// The offset instead comes from the browser for the exact instant being shown (the SDK bridge's
/// <c>GetUtcOffsetMinutesAsync</c>), which is also DST-correct.
/// </para>
/// <para>
/// The clock preference (12/24-hour) is the viewer's profile setting, delivered by the shell in the
/// frame payload. Both values are applied by the page before the first timestamp renders.
/// </para>
/// </remarks>
public sealed class ModuleTimeFormatter
{
    private readonly IJSRuntime _js;
    private readonly Dictionary<long, int> _offsetMinutesByHour = [];

    /// <summary>Initializes a new instance of the <see cref="ModuleTimeFormatter"/> class.</summary>
    /// <param name="js">JavaScript interop, used for the per-instant UTC offset.</param>
    public ModuleTimeFormatter(IJSRuntime js)
    {
        ArgumentNullException.ThrowIfNull(js);
        _js = js;
    }

    /// <summary>
    /// Gets or sets the clock used for the "today" and "current year" boundaries. Replaced by tests so
    /// they never depend on the wall clock.
    /// </summary>
    public TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>Gets or sets a value indicating whether times render with a 24-hour clock.</summary>
    public bool Use24HourClock { get; set; }

    /// <summary>Gets or sets the viewer's IANA time zone, for diagnostics and future use.</summary>
    public string TimeZoneId { get; set; } = "UTC";

    /// <summary>
    /// Gets the viewer's UTC offset, in minutes east of UTC, at <paramref name="utcInstant"/>.
    /// </summary>
    /// <param name="utcInstant">The instant to ask about.</param>
    /// <returns>The offset in minutes; 0 when JavaScript is unavailable or cannot parse the value.</returns>
    public async ValueTask<int> GetOffsetMinutesAsync(DateTime utcInstant)
    {
        var utc = NormalizeUtc(utcInstant);
        var bucket = utc.Ticks / TimeSpan.TicksPerHour;

        if (_offsetMinutesByHour.TryGetValue(bucket, out var cached))
        {
            return cached;
        }

        int offset;
        try
        {
            offset = await _js.InvokeAsync<int>(
                "dncModuleFrame.utcOffsetMinutes",
                utc.ToString("O", CultureInfo.InvariantCulture)).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // JavaScript interop is unavailable before the frame's first render; a later pass retries.
            return 0;
        }
        catch (JSException)
        {
            // The helper is missing (older bridge): render in UTC rather than throw.
            return 0;
        }

        _offsetMinutesByHour[bucket] = offset;
        return offset;
    }

    /// <summary>Formats a stored UTC instant according to <paramref name="kind"/>.</summary>
    /// <param name="utcInstant">The UTC instant.</param>
    /// <param name="kind">How much of the value to show.</param>
    /// <returns>The display text.</returns>
    public async ValueTask<string> FormatAsync(DateTime utcInstant, TimestampKind kind)
    {
        var utc = NormalizeUtc(utcInstant);
        var offset = await GetOffsetMinutesAsync(utc).ConfigureAwait(false);
        var local = utc.AddMinutes(offset);

        return kind switch
        {
            TimestampKind.Time => FormatTime(local),
            TimestampKind.DateAndTime => $"{local.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)} {FormatTime(local)}",
            _ => await FormatAutoAsync(utc, local).ConfigureAwait(false),
        };
    }

    /// <summary>
    /// Renders a UTC instant as an ISO-8601 value for a <c>datetime</c> attribute and a tooltip.
    /// </summary>
    /// <param name="utcInstant">The UTC instant.</param>
    /// <returns>The ISO string, or an empty string for <see cref="DateTime.MinValue"/>.</returns>
    public static string FormatIso(DateTime utcInstant)
    {
        if (utcInstant == default)
        {
            return string.Empty;
        }

        return NormalizeUtc(utcInstant).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    }

    private async ValueTask<string> FormatAutoAsync(DateTime utc, DateTime local)
    {
        var nowUtc = NormalizeUtc(Clock.GetUtcNow().UtcDateTime);
        var nowLocal = nowUtc.AddMinutes(await GetOffsetMinutesAsync(nowUtc).ConfigureAwait(false));

        if (local.Date == nowLocal.Date)
        {
            return FormatTime(local);
        }

        return local.Year == nowLocal.Year
            ? local.ToString("MMM d", CultureInfo.InvariantCulture)
            : local.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
    }

    private string FormatTime(DateTime local) =>
        local.ToString(Use24HourClock ? "HH:mm" : "h:mm tt", CultureInfo.InvariantCulture);

    private static DateTime NormalizeUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Local => value.ToUniversalTime(),
        DateTimeKind.Unspecified => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        _ => value,
    };
}
