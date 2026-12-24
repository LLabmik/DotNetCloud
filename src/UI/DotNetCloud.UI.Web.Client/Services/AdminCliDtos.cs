namespace DotNetCloud.UI.Web.Client.Services;

/// <summary>Availability of the Admin CLI (dncc) feature.</summary>
public sealed class AdminCliAvailabilityDto
{
    /// <summary>Whether the feature flag is on.</summary>
    public bool Enabled { get; set; }

    /// <summary>Whether the CLI binary is present and executable.</summary>
    public bool Available { get; set; }

    /// <summary>Reason when disabled or unavailable.</summary>
    public string? Reason { get; set; }

    /// <summary>Resolved CLI binary path.</summary>
    public string? CliPath { get; set; }
}

/// <summary>Availability plus the command catalog.</summary>
public sealed class AdminCliCatalogDto
{
    /// <summary>Whether the feature flag is on.</summary>
    public bool Enabled { get; set; }

    /// <summary>Whether the CLI binary is present and executable.</summary>
    public bool Available { get; set; }

    /// <summary>Reason when disabled or unavailable.</summary>
    public string? Reason { get; set; }

    /// <summary>Resolved CLI binary path.</summary>
    public string? CliPath { get; set; }

    /// <summary>Allowed commands.</summary>
    public List<AdminCliCommandDto> Commands { get; set; } = [];
}

/// <summary>One catalog command.</summary>
public sealed class AdminCliCommandDto
{
    /// <summary>Command path (e.g. <c>module list</c>).</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Command tokens.</summary>
    public List<string> Tokens { get; set; } = [];

    /// <summary>Category grouping.</summary>
    public string Category { get; set; } = string.Empty;

    /// <summary>One-line description.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>Usage line.</summary>
    public string Usage { get; set; } = string.Empty;

    /// <summary>ReadOnly, Mutating or Destructive.</summary>
    public string Risk { get; set; } = string.Empty;

    /// <summary>Whether the command may prompt interactively.</summary>
    public bool Interactive { get; set; }

    /// <summary>Example invocations.</summary>
    public List<string> Examples { get; set; } = [];

    /// <summary>Allowed options.</summary>
    public List<AdminCliOptionDto> Options { get; set; } = [];

    /// <summary>Positional arguments.</summary>
    public List<AdminCliArgumentDto> Arguments { get; set; } = [];
}

/// <summary>Option metadata for help rendering.</summary>
public sealed class AdminCliOptionDto
{
    /// <summary>Accepted option names.</summary>
    public List<string> Names { get; set; } = [];

    /// <summary>Display form of the names.</summary>
    public string Display { get; set; } = string.Empty;

    /// <summary>Description.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>Whether the option takes a value.</summary>
    public bool TakesValue { get; set; }

    /// <summary>Whether the value is a restricted path.</summary>
    public bool IsPath { get; set; }

    /// <summary>Optional closed value set.</summary>
    public List<string> AllowedValues { get; set; } = [];
}

/// <summary>Argument metadata for help rendering.</summary>
public sealed class AdminCliArgumentDto
{
    /// <summary>Argument name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Description.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>Whether the argument is required.</summary>
    public bool Required { get; set; }

    /// <summary>Whether the value is a restricted path.</summary>
    public bool IsPath { get; set; }

    /// <summary>Optional closed value set.</summary>
    public List<string> AllowedValues { get; set; } = [];
}

/// <summary>History entry shown in the recent commands list.</summary>
public sealed class AdminCliHistoryEntryDto
{
    /// <summary>Entry id.</summary>
    public Guid Id { get; set; }

    /// <summary>Validated command line.</summary>
    public string CommandLine { get; set; } = string.Empty;

    /// <summary>Risk classification.</summary>
    public string Risk { get; set; } = string.Empty;

    /// <summary>Lifecycle status.</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>Start time (UTC).</summary>
    public DateTime StartedAtUtc { get; set; }

    /// <summary>Finish time (UTC).</summary>
    public DateTime? FinishedAtUtc { get; set; }

    /// <summary>Exit code.</summary>
    public int? ExitCode { get; set; }

    /// <summary>Duration in milliseconds.</summary>
    public long? DurationMs { get; set; }
}

/// <summary>Session summary.</summary>
public sealed class AdminCliSessionSummaryDto
{
    /// <summary>Session id.</summary>
    public Guid SessionId { get; set; }

    /// <summary>Validated command line.</summary>
    public string CommandLine { get; set; } = string.Empty;

    /// <summary>Risk classification.</summary>
    public string Risk { get; set; } = string.Empty;

    /// <summary>running, waiting or exited.</summary>
    public string State { get; set; } = string.Empty;

    /// <summary>Sequence number of the last event.</summary>
    public long LastSeq { get; set; }

    /// <summary>Exit code once finished.</summary>
    public int? ExitCode { get; set; }

    /// <summary>Duration once finished.</summary>
    public long? DurationMs { get; set; }

    /// <summary>Start time (UTC).</summary>
    public DateTime StartedAtUtc { get; set; }

    /// <summary>Finish time (UTC).</summary>
    public DateTime? FinishedAtUtc { get; set; }
}

/// <summary>Result of an Admin CLI API call with structured errors.</summary>
/// <typeparam name="T">Payload type.</typeparam>
public sealed record AdminCliApiResult<T>(bool Success, T? Data, string? ErrorCode, string? ErrorMessage)
{
    /// <summary>Creates a success result.</summary>
    public static AdminCliApiResult<T> Ok(T? data) => new(true, data, null, null);

    /// <summary>Creates a failure result.</summary>
    public static AdminCliApiResult<T> Fail(string? code, string? message) => new(false, default, code, message);
}

/// <summary>Confirmation token response.</summary>
public sealed class AdminCliConfirmResponseDto
{
    /// <summary>One-time token.</summary>
    public string Token { get; set; } = string.Empty;

    /// <summary>Token lifetime in seconds.</summary>
    public int ExpiresInSeconds { get; set; }

    /// <summary>Normalized command the token is bound to.</summary>
    public string Command { get; set; } = string.Empty;
}

/// <summary>Parsed SSE event payload from the session stream.</summary>
public sealed class AdminCliStreamEventDto
{
    /// <summary>output, status, exited or error.</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>Sequence number.</summary>
    public long Seq { get; set; }

    /// <summary>stdout or stderr.</summary>
    public string? Stream { get; set; }

    /// <summary>Output segments.</summary>
    public List<AdminCliSegmentDto>? Segments { get; set; }

    /// <summary>Session state (status event).</summary>
    public string? State { get; set; }

    /// <summary>Exit code (exited event).</summary>
    public int? ExitCode { get; set; }

    /// <summary>Duration in ms (exited event).</summary>
    public long? DurationMs { get; set; }

    /// <summary>Final history status (exited event).</summary>
    public string? Status { get; set; }

    /// <summary>Error code (error event).</summary>
    public string? Code { get; set; }

    /// <summary>Error message (error event).</summary>
    public string? Message { get; set; }
}

/// <summary>One styled output segment.</summary>
public sealed class AdminCliSegmentDto
{
    /// <summary>Text to render.</summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>CSS classes (e.g. ansi-green).</summary>
    public string? Css { get; set; }
}
