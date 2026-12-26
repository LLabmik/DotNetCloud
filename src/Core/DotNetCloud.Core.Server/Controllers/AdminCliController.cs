using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Auth.Authorization;
using DotNetCloud.Core.Capabilities;
using System.Text;
using DotNetCloud.Core.Server.AdminCli;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Server.Controllers;

/// <summary>
/// Admin CLI web console API: catalog, confirmation tokens, history, session control and the
/// Server-Sent Events output stream.
/// </summary>
[ApiController]
[Route("api/v1/core/admin/cli")]
[Authorize(Policy = AuthorizationPolicies.RequireAdmin)]
public sealed class AdminCliController : ApiControllerBase
{
    private readonly AdminCliOptions _options;
    private readonly AdminCliSessionManager _sessions;
    private readonly AdminCliConfirmationService _confirmations;
    private readonly AdminCliHistoryService _history;
    private readonly IAuditLogger _auditLogger;
    private readonly ILogger<AdminCliController> _logger;

    /// <summary>Initializes a new instance of the <see cref="AdminCliController"/> class.</summary>
    public AdminCliController(
        AdminCliOptions options,
        AdminCliSessionManager sessions,
        AdminCliConfirmationService confirmations,
        AdminCliHistoryService history,
        IAuditLogger auditLogger,
        ILogger<AdminCliController> logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _confirmations = confirmations ?? throw new ArgumentNullException(nameof(confirmations));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _auditLogger = auditLogger ?? throw new ArgumentNullException(nameof(auditLogger));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Returns feature availability and the command catalog.</summary>
    [HttpGet("catalog")]
    public IActionResult GetCatalog()
    {
        if (DisabledIfNeeded() is { } disabled)
        {
            return disabled;
        }

        var availability = AdminCliEnvironment.GetAvailability(_options);
        var commands = AdminCliCommandCatalog.All.Select(ToDto).ToList();
        return Ok(new
        {
            success = true,
            data = new
            {
                enabled = availability.Enabled,
                available = availability.Available,
                reason = availability.Reason,
                cliPath = availability.CliPath,
                commands
            }
        });
    }

    /// <summary>Returns current feature availability.</summary>
    [HttpGet("availability")]
    public IActionResult GetAvailability()
    {
        var availability = AdminCliEnvironment.GetAvailability(_options);
        return Ok(new
        {
            success = true,
            data = new
            {
                enabled = availability.Enabled,
                available = availability.Available,
                reason = availability.Reason,
                cliPath = availability.CliPath
            }
        });
    }

    /// <summary>Issues a one-time confirmation token for a destructive command.</summary>
    [HttpPost("confirm")]
    public async Task<IActionResult> ConfirmAsync([FromBody] AdminCliConfirmRequest request, CancellationToken cancellationToken)
    {
        if (DisabledIfNeeded() is { } disabled)
        {
            return disabled;
        }

        if (!TryGetUserId(out var userId) || userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var policy = CreatePolicy();
        var parsed = policy.Parse(request.Command);
        if (!parsed.Success || parsed.Definition is null)
        {
            return BadRequest(Error("INVALID_COMMAND", parsed.Error ?? "Invalid command."));
        }

        if (parsed.Definition.Risk != AdminCliCommandRisk.Destructive)
        {
            return BadRequest(Error("NOT_DESTRUCTIVE", "This command does not require confirmation."));
        }

        var token = _confirmations.Issue(userId, parsed.DisplayCommand);
        return Ok(new { success = true, data = new { token, expiresInSeconds = 60, command = parsed.DisplayCommand } });
    }

    /// <summary>Returns recent command history for the current admin.</summary>
    [HttpGet("history")]
    public async Task<IActionResult> GetHistoryAsync(CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId) || userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var entries = await _history.ListAsync(userId, Math.Max(1, _options.HistoryMaxEntries), cancellationToken);
        return Ok(new
        {
            success = true,
            data = entries.Select(e => new
            {
                id = e.Id,
                commandLine = e.CommandLine,
                risk = e.Risk,
                status = e.Status,
                startedAtUtc = e.StartedAtUtc,
                finishedAtUtc = e.FinishedAtUtc,
                exitCode = e.ExitCode,
                durationMs = e.DurationMs
            }).ToList()
        });
    }

    /// <summary>Clears the current admin's command history.</summary>
    [HttpDelete("history")]
    public async Task<IActionResult> ClearHistoryAsync(CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId) || userId == Guid.Empty)
        {
            return Unauthorized();
        }

        await _history.ClearAsync(userId, cancellationToken);
        return Ok(new { success = true });
    }

    /// <summary>Starts a command and returns immediately with the session id.</summary>
    [HttpPost("sessions")]
    public async Task<IActionResult> StartSessionAsync([FromBody] AdminCliStartRequest request, CancellationToken cancellationToken)
    {
        if (DisabledIfNeeded() is { } disabled)
        {
            return disabled;
        }

        if (!TryGetUserId(out var userId) || userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var roles = GetRoles();
        var parsed = CreatePolicy().Parse(request.Command);
        if (!parsed.Success || parsed.Definition is null)
        {
            var message = parsed.Error ?? "Invalid command.";
            await WriteRejectionAuditAsync(userId, roles, parsed.DisplayCommand, message, cancellationToken);
            return BadRequest(Error("INVALID_COMMAND", message));
        }

        var result = await _sessions.StartAsync(userId, roles, parsed, request.ConfirmToken, cancellationToken);
        if (!result.Success)
        {
            await WriteRejectionAuditAsync(userId, roles, parsed.DisplayCommand, result.ErrorMessage ?? "Rejected", cancellationToken);
            var error = Error(result.ErrorCode ?? "START_FAILED", result.ErrorMessage ?? "Command could not be started.");
            if (result.ErrorCode is "SESSION_ACTIVE" or "TOO_MANY_SESSIONS")
            {
                return Conflict(error);
            }

            if (result.ErrorCode == "SPAWN_FAILED")
            {
                return StatusCode(StatusCodes.Status500InternalServerError, error);
            }

            return BadRequest(error);
        }

        return Ok(new { success = true, data = result.Session });
    }

    /// <summary>Gets the caller's current session (running or finished-awaiting-dismissal).</summary>
    [HttpGet("sessions/current")]
    public IActionResult GetCurrentSession()
    {
        if (DisabledIfNeeded() is { } disabled)
        {
            return disabled;
        }

        if (!TryGetUserId(out var userId) || userId == Guid.Empty)
        {
            return Unauthorized();
        }

        return Ok(new { success = true, data = _sessions.GetCurrent(userId) });
    }

    /// <summary>Streams a session's output as Server-Sent Events, replaying from <paramref name="afterSeq"/>.</summary>
    [HttpGet("sessions/{sessionId:guid}/stream")]
    public async Task<IActionResult> StreamSessionAsync(Guid sessionId, [FromQuery] long afterSeq = 0)
    {
        if (DisabledIfNeeded() is { } disabled)
        {
            return disabled;
        }

        if (!TryGetUserId(out var userId) || userId == Guid.Empty)
        {
            return Unauthorized();
        }

        if (_sessions.GetOwnedSession(userId, sessionId) is null)
        {
            return NotFound(Error("SESSION_NOT_FOUND", "Session not found."));
        }

        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache";
        Response.Headers["X-Accel-Buffering"] = "no";

        var readerCts = _sessions.RegisterReader(sessionId, HttpContext.RequestAborted);
        var ct = readerCts.Token;
        var cursor = Math.Max(0, afterSeq);

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var events = _sessions.GetEventsAfter(sessionId, cursor);
                if (events.Count > 0)
                {
                    var batch = new StringBuilder();
                    foreach (var ev in events)
                    {
                        batch.Append("data: ").Append(ev.Json).Append("\n\n");
                        cursor = ev.Seq;
                    }

                    await WriteSseAsync(batch.ToString(), ct).ConfigureAwait(false);
                }

                var summary = _sessions.GetOwnedSession(userId, sessionId);
                if (summary is null)
                {
                    break;
                }

                if (summary.State == "exited" && cursor >= summary.LastSeq)
                {
                    break;
                }

                var signaled = await _sessions.WaitForChangeAsync(sessionId, TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
                if (!signaled && !ct.IsCancellationRequested)
                {
                    await WriteSseAsync(": ping\n\n", ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Client disconnected or a newer reader superseded this one.
        }
        catch (IOException)
        {
            // Client disconnected.
        }
        finally
        {
            _sessions.UnregisterReader(sessionId, readerCts);
        }

        return new EmptyResult();
    }

    /// <summary>Writes one line of input to the running session's stdin.</summary>
    [HttpPost("sessions/{sessionId:guid}/input")]
    public async Task<IActionResult> SendInputAsync(Guid sessionId, [FromBody] AdminCliInputRequest request, CancellationToken cancellationToken)
    {
        if (DisabledIfNeeded() is { } disabled)
        {
            return disabled;
        }

        if (!TryGetUserId(out var userId) || userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var (success, error) = await _sessions.SendInputAsync(userId, sessionId, request.Text, cancellationToken);
        return success
            ? Ok(new { success = true })
            : BadRequest(Error("INPUT_FAILED", error ?? "Input could not be sent."));
    }

    /// <summary>Requests cancellation of a running session.</summary>
    [HttpPost("sessions/{sessionId:guid}/cancel")]
    public async Task<IActionResult> CancelSessionAsync(Guid sessionId)
    {
        if (DisabledIfNeeded() is { } disabled)
        {
            return disabled;
        }

        if (!TryGetUserId(out var userId) || userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var (success, error) = await _sessions.CancelAsync(userId, sessionId);
        return success
            ? Ok(new { success = true })
            : NotFound(Error("SESSION_NOT_FOUND", error ?? "Session not found."));
    }

    /// <summary>Dismisses a finished session or cancels and dismisses a running one.</summary>
    [HttpPost("sessions/{sessionId:guid}/close")]
    public async Task<IActionResult> CloseSessionAsync(Guid sessionId)
    {
        if (DisabledIfNeeded() is { } disabled)
        {
            return disabled;
        }

        if (!TryGetUserId(out var userId) || userId == Guid.Empty)
        {
            return Unauthorized();
        }

        var closed = await _sessions.CloseAsync(userId, sessionId);
        return closed
            ? Ok(new { success = true })
            : NotFound(Error("SESSION_NOT_FOUND", "Session not found."));
    }

    private IActionResult? DisabledIfNeeded() =>
        _options.Enabled
            ? null
            : NotFound(Error("DISABLED", "Admin CLI is disabled in server configuration."));

    private AdminCliCommandPolicy CreatePolicy()
    {
        var cliPath = AdminCliEnvironment.ResolveCliPath(_options);
        var workingDirectory = cliPath is not null
            ? Path.GetDirectoryName(cliPath) ?? AppContext.BaseDirectory
            : AppContext.BaseDirectory;
        return new AdminCliCommandPolicy(_options, workingDirectory);
    }

    private string[] GetRoles() =>
        User.FindAll("role")
            .Concat(User.FindAll(System.Security.Claims.ClaimTypes.Role))
            .Select(c => c.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private async Task WriteRejectionAuditAsync(Guid userId, string[] roles, string command, string reason, CancellationToken cancellationToken)
    {
        try
        {
            await _auditLogger.LogAsync(new AuditEntry
            {
                Caller = new CallerContext(userId, roles, CallerType.User),
                ModuleId = "dotnetcloud.core",
                Action = AuditAction.AdminCliCommand,
                EntityType = "AdminCliSession",
                EntityId = Guid.CreateVersion7(),
                Description = $"Admin CLI command rejected: {command} ({reason})"
            }, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to write Admin CLI rejection audit entry.");
        }
    }

    private async Task WriteSseAsync(string payload, CancellationToken ct)
    {
        await Response.WriteAsync(payload, ct).ConfigureAwait(false);
        await Response.Body.FlushAsync(ct).ConfigureAwait(false);
    }

    private static object Error(string code, string message) => new { success = false, error = new { code, message } };

    private static object ToDto(AdminCliCommandDefinition definition) => new
    {
        path = definition.Path,
        tokens = definition.Tokens,
        category = definition.Category,
        description = definition.Description,
        usage = definition.Usage,
        risk = definition.Risk.ToString(),
        interactive = definition.Interactive,
        examples = definition.Examples ?? [],
        options = definition.Options.Select(o => new
        {
            names = o.Names,
            display = o.Display,
            description = o.Description,
            takesValue = o.TakesValue,
            isPath = o.IsPath,
            allowedValues = o.AllowedValues ?? []
        }).ToList(),
        arguments = definition.Arguments.Select(a => new
        {
            name = a.Name,
            description = a.Description,
            required = a.Required,
            isPath = a.IsPath,
            allowedValues = a.AllowedValues ?? []
        }).ToList()
    };
}

/// <summary>Start-session request body.</summary>
public sealed class AdminCliStartRequest
{
    /// <summary>Command line typed by the administrator.</summary>
    public string Command { get; set; } = string.Empty;

    /// <summary>One-time confirmation token for destructive commands.</summary>
    public string? ConfirmToken { get; set; }
}

/// <summary>Confirmation-token request body.</summary>
public sealed class AdminCliConfirmRequest
{
    /// <summary>Command line to confirm.</summary>
    public string Command { get; set; } = string.Empty;
}

/// <summary>Input request body.</summary>
public sealed class AdminCliInputRequest
{
    /// <summary>Line of stdin input.</summary>
    public string? Text { get; set; }
}
