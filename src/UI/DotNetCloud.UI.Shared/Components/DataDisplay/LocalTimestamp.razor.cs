using DotNetCloud.UI.Shared.Services;
using Microsoft.AspNetCore.Components;

namespace DotNetCloud.UI.Shared.Components.DataDisplay;

/// <summary>
/// Code-behind for <see cref="LocalTimestamp"/>: formats a UTC instant for the viewer.
/// </summary>
public partial class LocalTimestamp
{
    private string _text = string.Empty;
    private string _iso = string.Empty;

    /// <summary>Gets or sets the stored UTC instant to display.</summary>
    [Parameter]
    public DateTime? Utc { get; set; }

    /// <summary>Gets or sets how much of the value to show.</summary>
    [Parameter]
    public TimestampKind Kind { get; set; } = TimestampKind.Auto;

    /// <summary>Gets or sets an optional CSS class for the rendered element.</summary>
    [Parameter]
    public string? CssClass { get; set; }

    [Inject]
    private ModuleTimeFormatter Formatter { get; set; } = default!;

    /// <inheritdoc />
    protected override async Task OnParametersSetAsync()
    {
        if (Utc is not { } value || value == default)
        {
            _text = string.Empty;
            _iso = string.Empty;
            return;
        }

        _iso = ModuleTimeFormatter.FormatIso(value);
        _text = await Formatter.FormatAsync(value, Kind).ConfigureAwait(false);
    }
}
